using System.IO.Compression;
using System.Text;

namespace LumaBeauty.IntegrationTests;

/// <summary>Small real files of every format the files API accepts, and a few it must refuse.</summary>
internal static class FileSamples
{
    public const string PdfType = "application/pdf";
    public const string DocxType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>A real 1x1 PNG.</summary>
    public static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    public static readonly byte[] Jpeg =
        { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0xFF, 0xD9 };

    public static readonly byte[] Webp =
        Encoding.ASCII.GetBytes("RIFF").Concat(new byte[] { 0x1A, 0x00, 0x00, 0x00 })
            .Concat(Encoding.ASCII.GetBytes("WEBPVP8 ")).Concat(new byte[18]).ToArray();

    public static readonly byte[] Pdf = Encoding.ASCII.GetBytes(
        "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");

    public static readonly byte[] Csv = Encoding.UTF8.GetBytes("sku,name\r\nLB-1,Lipstick\r\nLB-2,روج\r\n");

    public static readonly byte[] Text = Encoding.UTF8.GetBytes("Supplier price list, March.\nSee attached sheet.\n");

    public static byte[] Docx() => OpenXmlPackage("word/document.xml");

    public static byte[] Xlsx() => OpenXmlPackage("xl/workbook.xml");

    /// <summary>The bytes of <paramref name="start"/> padded with zeros to exactly <paramref name="length"/>.</summary>
    public static byte[] PaddedTo(byte[] start, int length)
    {
        var bytes = new byte[length];
        start.CopyTo(bytes, 0);
        return bytes;
    }

    /// <summary>A text file of exactly <paramref name="length"/> bytes (so it is still text at the size cap).</summary>
    public static byte[] TextOfLength(int length) => Encoding.ASCII.GetBytes(new string('a', length));

    private static byte[] OpenXmlPackage(string mainPart)
    {
        using var stream = new MemoryStream();
        using (var package = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(package, "[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            Write(package, mainPart, "<root/>");
        }

        return stream.ToArray();
    }

    private static void Write(ZipArchive package, string name, string content)
    {
        using var writer = new StreamWriter(package.CreateEntry(name).Open(), Encoding.UTF8);
        writer.Write(content);
    }
}
