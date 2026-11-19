using LumaBeauty.Domain.Files;
using LumaBeauty.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace LumaBeauty.UnitTests;

/// <summary>The disk side of storing a file, against a real temporary folder.</summary>
public sealed class LocalFileStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "luma-storage-tests", Guid.NewGuid().ToString("N"));
    private readonly LocalFileStorage _storage;

    public LocalFileStorageTests() => _storage = StorageAt(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static LocalFileStorage StorageAt(string root, string publicBase = "/media") =>
        new(new FileStorageOptions(root, "images", "documents", publicBase), NullLogger<LocalFileStorage>.Instance);

    private static byte[] Bytes(params byte[] bytes) => bytes;

    [Fact]
    public async Task Each_kind_is_written_to_its_own_folder_under_the_one_root()
    {
        await _storage.SaveAsync(FileKind.Image, "a.png", Bytes(1, 2, 3));
        await _storage.SaveAsync(FileKind.Document, "b.pdf", Bytes(4, 5));

        Assert.Equal(Bytes(1, 2, 3), await File.ReadAllBytesAsync(Path.Combine(_root, "images", "a.png")));
        Assert.Equal(Bytes(4, 5), await File.ReadAllBytesAsync(Path.Combine(_root, "documents", "b.pdf")));
        Assert.False(File.Exists(Path.Combine(_root, "documents", "a.png")));
        Assert.False(File.Exists(Path.Combine(_root, "images", "b.pdf")));
    }

    [Fact]
    public async Task A_saved_file_is_complete_and_nothing_else_is_left_beside_it()
    {
        await _storage.SaveAsync(FileKind.Image, "a.png", Bytes(1, 2, 3));

        Assert.Equal(["a.png"], Directory.GetFiles(Path.Combine(_root, "images")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_name_that_is_taken_is_never_overwritten_and_the_failed_attempt_leaves_no_litter()
    {
        await _storage.SaveAsync(FileKind.Image, "a.png", Bytes(1, 2, 3));

        await Assert.ThrowsAsync<IOException>(() => _storage.SaveAsync(FileKind.Image, "a.png", Bytes(9, 9)));

        Assert.Equal(Bytes(1, 2, 3), await File.ReadAllBytesAsync(Path.Combine(_root, "images", "a.png")));
        Assert.Equal(["a.png"], Directory.GetFiles(Path.Combine(_root, "images")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_cancelled_save_leaves_no_file_behind()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _storage.SaveAsync(FileKind.Image, "a.png", new byte[1024], cancelled.Token));

        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "images")));
    }

    [Fact]
    public async Task A_stored_file_reads_back_and_a_missing_one_is_nothing()
    {
        await _storage.SaveAsync(FileKind.Document, "b.pdf", Bytes(4, 5, 6));

        await using (var stream = _storage.OpenRead(FileKind.Document, "b.pdf"))
        {
            Assert.NotNull(stream);
            using var copy = new MemoryStream();
            await stream!.CopyToAsync(copy);
            Assert.Equal(Bytes(4, 5, 6), copy.ToArray());
        }

        Assert.Null(_storage.OpenRead(FileKind.Document, "missing.pdf"));
        // Another kind's folder is another place: the same name is not there.
        Assert.Null(_storage.OpenRead(FileKind.Image, "b.pdf"));
    }

    [Fact]
    public async Task Deleting_takes_the_file_away_and_deleting_what_is_not_there_is_not_an_error()
    {
        await _storage.SaveAsync(FileKind.Image, "a.png", Bytes(1));

        _storage.Delete(FileKind.Image, "a.png");
        _storage.Delete(FileKind.Image, "a.png");
        _storage.Delete(FileKind.Document, "never-existed.pdf");

        Assert.False(File.Exists(Path.Combine(_root, "images", "a.png")));
    }

    [Theory]
    [InlineData("../escape.png")]
    [InlineData(@"..\escape.png")]
    [InlineData("sub/inside.png")]
    [InlineData(@"C:\absolute.png")]
    [InlineData("")]
    public async Task A_stored_name_can_never_lead_out_of_its_folder(string name)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _storage.SaveAsync(FileKind.Image, name, Bytes(1)));
        Assert.Throws<ArgumentException>(() => _storage.OpenRead(FileKind.Image, name));
        Assert.Throws<ArgumentException>(() => _storage.Delete(FileKind.Image, name));
    }

    [Fact]
    public void Only_images_have_a_public_address_and_it_follows_the_configured_path()
    {
        Assert.Equal("/media/a.png", _storage.PublicUrl(FileKind.Image, "a.png"));
        Assert.Equal("/pictures/a.png", StorageAt(_root, "/pictures").PublicUrl(FileKind.Image, "a.png"));
        Assert.Null(_storage.PublicUrl(FileKind.Document, "b.pdf"));
    }

    [Fact]
    public async Task Moving_the_root_changes_where_files_go_and_nothing_else()
    {
        var elsewhere = Path.Combine(_root, "moved");

        await StorageAt(_root).SaveAsync(FileKind.Image, "a.png", Bytes(1));
        await StorageAt(elsewhere).SaveAsync(FileKind.Image, "a.png", Bytes(2));

        Assert.Equal(Bytes(1), await File.ReadAllBytesAsync(Path.Combine(_root, "images", "a.png")));
        Assert.Equal(Bytes(2), await File.ReadAllBytesAsync(Path.Combine(elsewhere, "images", "a.png")));
    }
}
