using System.Text;
using LumaBeauty.Application.Files;

namespace LumaBeauty.UnitTests;

/// <summary>What each kind of file accepts, and how a declared type and the bytes decide together.</summary>
public sealed class FilePolicyTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n");
    private static readonly byte[] Csv = Encoding.UTF8.GetBytes("sku,name\r\nLB-1,Lipstick\r\n");

    [Fact]
    public void The_bytes_decide_the_format_so_a_png_sent_as_webp_is_stored_as_the_png_it_is()
    {
        Assert.Same(FileTypes.Png, FilePolicy.Images.Identify(Png, "image/webp"));
        Assert.Same(FileTypes.Png, FilePolicy.Images.Identify(Png, "image/png"));
    }

    [Fact]
    public void A_picture_format_the_policy_does_not_list_is_no_image_whatever_it_is_called()
    {
        var gif = Encoding.ASCII.GetBytes("GIF89a\x01\x00\x01\x00");

        Assert.Null(FilePolicy.Images.Identify(gif, "image/png"));
        Assert.Null(FilePolicy.Images.Identify(Pdf, "image/png"));
    }

    [Fact]
    public void A_document_policy_does_not_take_pictures_nor_does_the_image_policy_take_documents()
    {
        Assert.Null(FilePolicy.Documents.Identify(Png, "application/pdf"));
        Assert.Null(FilePolicy.Images.Identify(Pdf, "application/pdf"));
    }

    [Fact]
    public void The_bytes_decide_between_binary_documents_whatever_was_declared()
    {
        Assert.Same(FileTypes.Pdf, FilePolicy.Documents.Identify(Pdf, "text/plain"));
    }

    [Theory]
    [InlineData("text/csv", ".csv")]
    [InlineData("TEXT/CSV", ".csv")]
    [InlineData("text/csv; charset=utf-8", ".csv")]
    [InlineData("application/csv", ".csv")]
    [InlineData("application/vnd.ms-excel", ".csv")]
    [InlineData("text/plain", ".txt")]
    public void Plain_text_cannot_tell_a_csv_from_a_text_file_so_the_declared_type_picks(string declared, string extension)
    {
        Assert.Equal(extension, FilePolicy.Documents.Identify(Csv, declared)?.Extension);
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("application/octet-stream")]
    [InlineData("")]
    [InlineData(null)]
    public void Plain_text_declared_as_anything_else_is_not_a_document(string? declared)
    {
        Assert.Null(FilePolicy.Documents.Identify(Csv, declared));
    }

    [Theory]
    [InlineData("image/jpeg", true)]
    [InlineData("image/png", true)]
    [InlineData("IMAGE/WEBP", true)]
    [InlineData("image/png; charset=binary", true)]
    [InlineData("image/svg+xml", false)]
    [InlineData("image/gif", false)]
    [InlineData("text/html", false)]
    [InlineData("application/pdf", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void An_image_may_only_be_declared_as_one_of_the_picture_formats(string? declared, bool acceptable)
    {
        Assert.Equal(acceptable, FilePolicy.Images.IsDeclaredAcceptable(declared));
    }

    [Theory]
    [InlineData("application/pdf", true)]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document", true)]
    [InlineData("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", true)]
    [InlineData("text/csv", true)]
    [InlineData("application/vnd.ms-excel", true)]
    [InlineData("text/plain", true)]
    [InlineData("application/msword", false)]
    [InlineData("application/octet-stream", false)]
    [InlineData("text/html", false)]
    [InlineData("image/png", false)]
    public void A_document_may_only_be_declared_as_one_of_the_document_formats(string declared, bool acceptable)
    {
        Assert.Equal(acceptable, FilePolicy.Documents.IsDeclaredAcceptable(declared));
    }
}
