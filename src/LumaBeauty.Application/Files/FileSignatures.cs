using System.IO.Compression;
using System.Runtime.InteropServices;

namespace LumaBeauty.Application.Files;

/// <summary>
/// Recognises a file by what is in it. A client's file name and declared type are only claims; a renamed script
/// declared as a picture still starts with the wrong bytes. Every check is pure and answers for one format.
/// </summary>
public static class FileSignatures
{
    public static bool IsJpeg(ReadOnlyMemory<byte> content)
    {
        var bytes = content.Span;
        return bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
    }

    public static bool IsPng(ReadOnlyMemory<byte> content)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        return content.Span.StartsWith(signature);
    }

    public static bool IsWebp(ReadOnlyMemory<byte> content)
    {
        var bytes = content.Span;
        return bytes.Length >= 12
            && bytes[..4].SequenceEqual("RIFF"u8)
            && bytes[8..12].SequenceEqual("WEBP"u8);
    }

    public static bool IsPdf(ReadOnlyMemory<byte> content) => content.Span.StartsWith("%PDF-"u8);

    /// <summary>A Word document: an Open XML package whose main part is <c>word/document.xml</c>.</summary>
    public static bool IsDocx(ReadOnlyMemory<byte> content) => IsOpenXmlPackage(content, "word/document.xml");

    /// <summary>An Excel workbook: an Open XML package whose main part is <c>xl/workbook.xml</c>.</summary>
    public static bool IsXlsx(ReadOnlyMemory<byte> content) => IsOpenXmlPackage(content, "xl/workbook.xml");

    /// <summary>
    /// Plain text: not empty and free of the control bytes that mark binary data (NUL above all, which every executable
    /// and every office file written before Open XML contains). No encoding is demanded, because a spreadsheet saved as
    /// CSV on an Arabic Windows machine is Windows-1256, not UTF-8, and is still a perfectly good CSV.
    /// </summary>
    public static bool IsText(ReadOnlyMemory<byte> content)
    {
        var bytes = content.Span;
        if (bytes.IsEmpty)
        {
            return false;
        }

        foreach (var value in bytes)
        {
            if (value < 0x20 && value != (byte)'\t' && value != (byte)'\n' && value != (byte)'\r')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// A ZIP file that holds both <c>[Content_Types].xml</c> and the format's main part. Only the central directory is
    /// read; nothing is ever decompressed, so a zip bomb costs nothing.
    /// </summary>
    private static bool IsOpenXmlPackage(ReadOnlyMemory<byte> content, string mainPart)
    {
        ReadOnlySpan<byte> zipSignature = [(byte)'P', (byte)'K', 3, 4];
        if (!content.Span.StartsWith(zipSignature))
        {
            return false;
        }

        try
        {
            using var stream = AsStream(content);
            using var package = new ZipArchive(stream, ZipArchiveMode.Read);

            var hasContentTypes = false;
            var hasMainPart = false;
            foreach (var entry in package.Entries)
            {
                hasContentTypes |= entry.FullName == "[Content_Types].xml";
                hasMainPart |= entry.FullName == mainPart;
            }

            return hasContentTypes && hasMainPart;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static MemoryStream AsStream(ReadOnlyMemory<byte> content) =>
        MemoryMarshal.TryGetArray(content, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(content.ToArray(), writable: false);
}
