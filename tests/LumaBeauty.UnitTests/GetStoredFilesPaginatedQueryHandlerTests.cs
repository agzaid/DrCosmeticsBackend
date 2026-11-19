using LumaBeauty.Application.Files;
using LumaBeauty.Application.UseCases.Files.Queries.GetStoredFilesPaginated;
using LumaBeauty.Domain.Files;

namespace LumaBeauty.UnitTests;

/// <summary>
/// What the file library answers. The rows hold no path, so the handler is the one place that knows a picture has a
/// public address and a document has none; it also decides what a caller may ask for in one page.
/// </summary>
public sealed class GetStoredFilesPaginatedQueryHandlerTests
{
    private sealed class FakeReads : IStoredFileReadQueries
    {
        public StoredFileSearchRequest? Asked { get; private set; }

        public List<StoredFileRow> Rows { get; } = new();

        public int Total { get; set; }

        public Task<StoredFilePage> SearchAsync(StoredFileSearchRequest request, CancellationToken cancellationToken = default)
        {
            Asked = request;
            return Task.FromResult(new StoredFilePage(Rows, Total == 0 ? Rows.Count : Total));
        }
    }

    private sealed class FakeStorage : IFileStorage
    {
        public Task SaveAsync(FileKind kind, string storedName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Stream? OpenRead(FileKind kind, string storedName) => null;

        public void Delete(FileKind kind, string storedName)
        {
        }

        public string? PublicUrl(FileKind kind, string storedName) => kind == FileKind.Image ? $"/media/{storedName}" : null;
    }

    private static StoredFileRow Row(FileKind kind, string name, string stored) =>
        new(Guid.NewGuid(), kind, name, stored, "application/octet-stream", 10, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    private static (GetStoredFilesPaginatedQueryHandler Handler, FakeReads Reads) Build()
    {
        var reads = new FakeReads();
        return (new GetStoredFilesPaginatedQueryHandler(reads, new FakeStorage()), reads);
    }

    [Fact]
    public async Task A_picture_gets_its_public_address_and_a_document_gets_none()
    {
        var (handler, reads) = Build();
        reads.Rows.Add(Row(FileKind.Image, "photo.png", "abc.png"));
        reads.Rows.Add(Row(FileKind.Document, "terms.pdf", "def.pdf"));

        var page = await handler.Handle(new GetStoredFilesPaginatedQuery(null, null, 1, 10), default);

        Assert.Equal("/media/abc.png", page.Items[0].PublicUrl);
        Assert.Null(page.Items[1].PublicUrl);
        Assert.Equal("photo.png", page.Items[0].FileName);
    }

    [Theory]
    [InlineData(0, 24)]
    [InlineData(-5, 24)]
    [InlineData(50, 50)]
    [InlineData(1000, 100)]
    public async Task A_page_is_never_larger_than_the_most_the_library_hands_out(int asked, int expected)
    {
        var (handler, reads) = Build();

        var page = await handler.Handle(new GetStoredFilesPaginatedQuery(null, null, 1, asked), default);

        Assert.Equal(expected, reads.Asked!.PageSize);
        Assert.Equal(expected, page.PageSize);
    }

    [Fact]
    public async Task A_page_below_the_first_is_the_first_and_a_blank_search_is_no_search()
    {
        var (handler, reads) = Build();

        await handler.Handle(new GetStoredFilesPaginatedQuery(FileKind.Document, "   ", 0, 10), default);

        Assert.Equal(1, reads.Asked!.Page);
        Assert.Null(reads.Asked.Search);
        Assert.Equal(FileKind.Document, reads.Asked.Kind);
    }

    [Fact]
    public async Task A_search_is_passed_on_without_its_spaces_and_the_total_is_the_whole_count()
    {
        var (handler, reads) = Build();
        reads.Rows.Add(Row(FileKind.Image, "photo.png", "abc.png"));
        reads.Total = 97;

        var page = await handler.Handle(new GetStoredFilesPaginatedQuery(null, "  price list ", 3, 10), default);

        Assert.Equal("price list", reads.Asked!.Search);
        Assert.Equal(3, page.Page);
        Assert.Equal(97, page.Total);
        Assert.Single(page.Items);
    }
}
