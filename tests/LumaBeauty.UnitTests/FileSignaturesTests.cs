using System.IO.Compression;
using System.Text;
using LumaBeauty.Application.Files;

namespace LumaBeauty.UnitTests;

/// <summary>
/// A file is what its bytes say it is. These are the cases a client can use to pass off one kind of file as another,
/// and the real files that must not be refused.
/// </summary>
public sealed class FileSignaturesTests
{
    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] OpenXml(string mainPart, bool withContentTypes = true)
    {
        using var stream = new MemoryStream();
        using (var package = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (withContentTypes)
            {
                using var types = new StreamWriter(package.CreateEntry("[Content_Types].xml").Open());
                types.Write("<Types/>");
            }

            using var part = new StreamWriter(package.CreateEntry(mainPart).Open());
            part.Write("<root/>");
        }

        return stream.ToArray();
    }

    [Fact]
    public void Each_image_format_is_recognised_by_its_first_bytes_and_by_nothing_else()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
        var webp = Ascii("RIFF").Concat(new byte[] { 0x1A, 0, 0, 0 }).Concat(Ascii("WEBPVP8 ")).ToArray();

        Assert.True(FileSignatures.IsJpeg(jpeg));
        Assert.True(FileSignatures.IsPng(png));
        Assert.True(FileSignatures.IsWebp(webp));

        Assert.False(FileSignatures.IsPng(jpeg));
        Assert.False(FileSignatures.IsWebp(png));
        Assert.False(FileSignatures.IsJpeg(webp));
    }

    [Theory]
    [InlineData("<?php system($_GET['c']); ?>")]
    [InlineData("<html><script>alert(1)</script></html>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]
    [InlineData("GIF89a")]
    [InlineData("")]
    public void Script_markup_and_unsupported_pictures_are_no_supported_image(string content)
    {
        var bytes = Ascii(content);

        Assert.False(FileSignatures.IsJpeg(bytes));
        Assert.False(FileSignatures.IsPng(bytes));
        Assert.False(FileSignatures.IsWebp(bytes));
    }

    [Fact]
    public void A_riff_container_is_only_a_webp_picture_when_it_says_so()
    {
        var wave = Ascii("RIFF").Concat(new byte[] { 0x1A, 0, 0, 0 }).Concat(Ascii("WAVEfmt ")).ToArray();

        Assert.False(FileSignatures.IsWebp(wave));
    }

    [Fact]
    public void A_pdf_starts_with_its_marker()
    {
        Assert.True(FileSignatures.IsPdf(Ascii("%PDF-1.7\n")));
        Assert.False(FileSignatures.IsPdf(Ascii(" %PDF-1.7")));
        Assert.False(FileSignatures.IsPdf(Ascii("PDF")));
    }

    [Fact]
    public void An_office_file_is_known_by_its_main_part_and_not_by_merely_being_a_zip()
    {
        var docx = OpenXml("word/document.xml");
        var xlsx = OpenXml("xl/workbook.xml");

        Assert.True(FileSignatures.IsDocx(docx));
        Assert.False(FileSignatures.IsXlsx(docx));
        Assert.True(FileSignatures.IsXlsx(xlsx));
        Assert.False(FileSignatures.IsDocx(xlsx));

        // A zip that is neither, or whose package is missing its content-types part, is not an office file.
        Assert.False(FileSignatures.IsDocx(OpenXml("readme.txt")));
        Assert.False(FileSignatures.IsDocx(OpenXml("word/document.xml", withContentTypes: false)));
    }

    [Fact]
    public void A_damaged_zip_is_refused_not_thrown_at_the_caller()
    {
        var damaged = OpenXml("word/document.xml");
        Array.Fill(damaged, (byte)0x7A, damaged.Length / 2, damaged.Length - damaged.Length / 2);

        Assert.False(FileSignatures.IsDocx(damaged));
        Assert.False(FileSignatures.IsXlsx(new byte[] { (byte)'P', (byte)'K', 3, 4 }));
    }

    [Fact]
    public void Text_is_whatever_is_free_of_binary_control_bytes_in_any_single_byte_encoding()
    {
        Assert.True(FileSignatures.IsText(Encoding.UTF8.GetBytes("sku,name\r\nLB-1,روج\r\n")));
        Assert.True(FileSignatures.IsText(Ascii("tab\tseparated\nvalues\r\n")));

        // Windows-1256: an Arabic spreadsheet saved as CSV on an Arabic Windows machine is not UTF-8.
        Assert.True(FileSignatures.IsText(new byte[] { 0xC7, 0xE1, 0xD5, 0xE4, 0xDD, 0x2C, 0x31 }));

        Assert.False(FileSignatures.IsText(Array.Empty<byte>()));
        Assert.False(FileSignatures.IsText(new byte[] { 0x4D, 0x5A, 0x90, 0x00 }));
        Assert.False(FileSignatures.IsText(new byte[] { 0x61, 0x62, 0x01, 0x63 }));
        Assert.False(FileSignatures.IsText(new byte[] { 0xFF, 0xFE, 0x61, 0x00 }));
    }
}
