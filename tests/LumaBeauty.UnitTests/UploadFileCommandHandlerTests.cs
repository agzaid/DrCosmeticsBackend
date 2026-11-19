using System.Text;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Files;
using LumaBeauty.Application.UseCases.Files.Commands.UploadFile;
using LumaBeauty.Domain.Files;

namespace LumaBeauty.UnitTests;

/// <summary>
/// What storing a file promises: the bytes and the record agree or neither survives, the name is the server's, and what
/// is recorded is what the bytes are, not what the client said. The disk and the database are replaced by fakes that can
/// be made to fail, because a failure between the two writes is the case a real run almost never produces.
/// </summary>
public sealed class UploadFileCommandHandlerTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF\n");

    private sealed class FakeStorage : IFileStorage
    {
        public Dictionary<(FileKind Kind, string Name), byte[]> Files { get; } = new();
        public List<(FileKind Kind, string Name)> Deleted { get; } = new();
        public Exception? FailSaveWith { get; set; }

        public Task SaveAsync(FileKind kind, string storedName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
        {
            if (FailSaveWith is not null)
            {
                throw FailSaveWith;
            }

            Files[(kind, storedName)] = content.ToArray();
            return Task.CompletedTask;
        }

        public Stream? OpenRead(FileKind kind, string storedName) =>
            Files.TryGetValue((kind, storedName), out var bytes) ? new MemoryStream(bytes) : null;

        public void Delete(FileKind kind, string storedName)
        {
            Deleted.Add((kind, storedName));
            Files.Remove((kind, storedName));
        }

        public string? PublicUrl(FileKind kind, string storedName) => kind == FileKind.Image ? $"/media/{storedName}" : null;
    }

    private sealed class FakeRepository : IStoredFileRepository
    {
        public List<StoredFile> Added { get; } = new();

        public void Add(StoredFile file) => Added.Add(file);

        public Task<StoredFile?> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Added.FirstOrDefault(file => file.Id == id));
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Exception? FailWith { get; set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            FailWith is null ? Task.FromResult(1) : throw FailWith;
    }

    private sealed class FakeUser : ICurrentUser
    {
        public string? Id => "user-42";
        public string? Role => "Admin";
        public bool IsAuthenticated => true;
        public bool IsAdmin => true;
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow { get; } = new(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);
    }

    private readonly FakeStorage _storage = new();
    private readonly FakeRepository _files = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly UploadFileCommandHandler _handler;

    public UploadFileCommandHandlerTests() =>
        _handler = new UploadFileCommandHandler(
            _storage, _files, _unitOfWork, new FakeUser(), new FixedClock(), TestLocalization.Application);

    private Task<Result<StoredFileDto>> UploadAsync(
        FileKind kind, byte[] bytes, string? name = "file.bin", string? declared = null, long? declaredLength = null) =>
        _handler.Handle(
            new UploadFileCommand(kind, new MemoryStream(bytes), name, declared, declaredLength ?? bytes.Length),
            CancellationToken.None);

    [Fact]
    public async Task A_file_is_stored_under_a_name_the_server_made_and_recorded_as_what_its_bytes_are()
    {
        var result = await UploadAsync(FileKind.Image, Png, @"C:\Users\me\Summer Look.JPG", "image/webp");

        Assert.True(result.IsSuccess);
        var stored = result.Value!;
        var (kind, storedName) = Assert.Single(_storage.Files.Keys);
        Assert.Equal(FileKind.Image, kind);
        Assert.Matches(@"^[0-9a-f]{32}\.png$", storedName);
        Assert.Equal(Png, _storage.Files[(kind, storedName)]);

        var record = Assert.Single(_files.Added);
        Assert.Equal(stored.Id, record.Id);
        Assert.Equal(storedName, record.StoredName);
        Assert.Equal($"{record.Id:N}.png", record.StoredName);
        Assert.Equal("image/png", record.ContentType);
        Assert.Equal("Summer Look.JPG", record.OriginalName);
        Assert.Equal(Png.Length, record.SizeBytes);
        Assert.Equal(FileKind.Image, record.Kind);
        Assert.Equal("Summer Look.JPG", stored.FileName);
    }

    [Fact]
    public async Task Who_stored_it_and_when_are_recorded()
    {
        await UploadAsync(FileKind.Document, Pdf, "list.pdf", "application/pdf");

        var record = Assert.Single(_files.Added);
        Assert.Equal("user-42", record.UploadedBy);
        Assert.Equal(new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc), record.UploadedAtUtc);
        Assert.Equal(FileKind.Document, record.Kind);
    }

    [Fact]
    public async Task Two_uploads_of_the_same_bytes_never_share_a_name()
    {
        await UploadAsync(FileKind.Image, Png, "a.png", "image/png");
        await UploadAsync(FileKind.Image, Png, "a.png", "image/png");

        Assert.Equal(2, _storage.Files.Count);
        Assert.Equal(2, _files.Added.Select(file => file.Id).Distinct().Count());
    }

    [Fact]
    public async Task When_the_record_cannot_be_saved_the_file_is_taken_back_and_the_failure_is_not_hidden()
    {
        _unitOfWork.FailWith = new InvalidOperationException("database is down");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => UploadAsync(FileKind.Image, Png, "a.png", "image/png"));

        Assert.Equal("database is down", failure.Message);
        // Nothing is left on disk that no row knows about.
        Assert.Empty(_storage.Files);
        Assert.Single(_storage.Deleted);
    }

    [Fact]
    public async Task When_the_file_cannot_be_written_no_record_is_kept()
    {
        _storage.FailSaveWith = new IOException("disk full");

        await Assert.ThrowsAsync<IOException>(() => UploadAsync(FileKind.Image, Png, "a.png", "image/png"));

        // A row that points at nothing would be a broken promise to everyone who reads it later.
        Assert.Empty(_files.Added);
    }

    [Fact]
    public async Task A_file_over_the_limit_is_refused_by_its_real_size_whatever_the_client_declared()
    {
        var tooBig = new byte[5 * 1024 * 1024 + 1];
        Png.CopyTo(tooBig, 0);

        var result = await UploadAsync(FileKind.Image, tooBig, "a.png", "image/png", declaredLength: 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.ValidationFailed, result.Error!.Code);
        Assert.Equal(["The image must be 5 MB or smaller."], result.Error.Fields!["file"]);
        Assert.Empty(_storage.Files);
        Assert.Empty(_files.Added);
    }

    [Fact]
    public async Task A_file_of_exactly_the_limit_is_accepted()
    {
        var atLimit = new byte[5 * 1024 * 1024];
        Png.CopyTo(atLimit, 0);

        var result = await UploadAsync(FileKind.Image, atLimit, "a.png", "image/png");

        Assert.True(result.IsSuccess);
        Assert.Equal(atLimit.Length, Assert.Single(_files.Added).SizeBytes);
    }

    [Theory]
    [InlineData("<?php system($_GET['c']); ?>")]
    [InlineData("<html><script>alert(1)</script></html>")]
    [InlineData("GIF89a")]
    public async Task Bytes_that_are_no_accepted_image_are_refused_whatever_the_client_declared(string content)
    {
        var result = await UploadAsync(FileKind.Image, Encoding.ASCII.GetBytes(content), "a.png", "image/png");

        Assert.False(result.IsSuccess);
        Assert.Equal(["Upload a JPEG, PNG or WebP image"], result.Error!.Fields!["file"]);
        Assert.Empty(_storage.Files);
        Assert.Empty(_files.Added);
    }

    [Fact]
    public async Task A_picture_offered_as_a_document_is_refused()
    {
        var result = await UploadAsync(FileKind.Document, Png, "a.pdf", "application/pdf");

        Assert.False(result.IsSuccess);
        Assert.Equal(
            ["Upload a PDF, Word (.docx), Excel (.xlsx), CSV or text document"], result.Error!.Fields!["file"]);
    }

    [Fact]
    public async Task An_empty_stream_is_a_request_to_choose_a_file_and_so_is_no_stream()
    {
        var empty = await UploadAsync(FileKind.Image, Array.Empty<byte>(), "a.png", "image/png");
        var none = await _handler.Handle(
            new UploadFileCommand(FileKind.Image, null, null, null, 0), CancellationToken.None);

        Assert.Equal(["Choose an image to upload"], empty.Error!.Fields!["file"]);
        Assert.Equal(["Choose an image to upload"], none.Error!.Fields!["file"]);
        Assert.Empty(_files.Added);
    }

    [Fact]
    public async Task A_refusal_has_one_problem_so_its_summary_is_that_problem_in_the_language_of_the_request()
    {
        using var _ = TestLocalization.In("ar");

        var result = await UploadAsync(FileKind.Image, Encoding.ASCII.GetBytes("<?php ?>"), "a.png", "image/png");

        var message = "يرجى رفع صورة بصيغة JPEG أو PNG أو WebP";
        Assert.Equal([message], result.Error!.Fields!["file"]);
        Assert.Equal(message, result.Error.Message);
    }
}
