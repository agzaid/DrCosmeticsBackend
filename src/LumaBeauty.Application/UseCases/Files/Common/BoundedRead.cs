namespace LumaBeauty.Application.UseCases.Files.Common;

internal static class BoundedRead
{
    private const int ChunkSize = 81920;

    /// <summary>
    /// Every byte of the stream, or <see langword="null"/> when there are more than <paramref name="maxBytes"/>.
    /// It stops one chunk past the limit, so an oversized body is refused without being held in memory, and a body of
    /// exactly <paramref name="maxBytes"/> is accepted.
    /// </summary>
    public static async Task<ReadOnlyMemory<byte>?> ReadAtMostAsync(
        Stream stream,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[ChunkSize];

        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        // Disposing a MemoryStream leaves its array alone, so the bytes can be handed on without a second copy.
        return buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
    }
}
