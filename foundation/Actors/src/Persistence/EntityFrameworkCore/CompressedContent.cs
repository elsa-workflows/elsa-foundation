using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;

namespace Elsa.Actors.Persistence.EntityFrameworkCore;

/// <summary>
/// How a column keeps text of any size. Large text is compressed before it is saved, because the state of an actor often holds the same value
/// several times (a request, what was read from it, the variable that keeps it), and because a database that compresses the column itself spends
/// far more time on it. The first byte says which form a value has: text starts with a byte of UTF-8, and a compressed value with <see cref="Brotli"/>.
/// </summary>
[Experimental("ELSAEXP001")]
public static class CompressedContent
{
    // It is followed by the length of the text (32 bits, little-endian) and the Brotli stream. Neither UTF-8 nor RootSelfContent uses this byte,
    // nor F8 to FD, which are free for another form.
    private const byte Brotli = 0xfe;
    private const int HeaderBytes = 1 + sizeof(int);
    // Below about this size PostgreSQL keeps the value in its row, where compressing it gains nothing.
    private const int SmallestToCompress = 2_048;
    // Neither a state nor a recorded value may be larger. A damaged length must not reserve more than that.
    private const int LargestText = 16 * 1024 * 1024;
    // The lowest quality that finds a copy anywhere in the window of 4 MiB. The two below it look back 256 KiB, less than many documents take.
    private const int Quality = 2, WindowBits = 22;

    /// <summary>The bytes to store for <paramref name="text"/>, or the text itself when compressing does not make it smaller.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static byte[]? Compress(byte[]? text)
    {
        if (text is null || text.Length < SmallestToCompress) return text;
        var buffer = ArrayPool<byte>.Shared.Rent(text.Length);
        try
        {
            if (!BrotliEncoder.TryCompress(text, buffer.AsSpan(HeaderBytes, text.Length - HeaderBytes), out var length, Quality, WindowBits)) return text;
            buffer[0] = Brotli;
            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(1), text.Length);
            return buffer.AsSpan(0, HeaderBytes + length).ToArray();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>The text that <see cref="Compress"/> was given.</summary>
    /// <exception cref="FormatException">The compressed value is damaged.</exception>
    [return: NotNullIfNotNull(nameof(stored))]
    public static byte[]? Decompress(byte[]? stored)
    {
        if (stored is not [Brotli, ..]) return stored;
        if (stored.Length < HeaderBytes || BinaryPrimitives.ReadInt32LittleEndian(stored.AsSpan(1)) is not (> 0 and <= LargestText and var length))
            throw new FormatException("Incomplete compressed content.");
        var text = new byte[length];
        if (!BrotliDecoder.TryDecompress(stored.AsSpan(HeaderBytes), text, out var written) || written != length)
            throw new FormatException("Damaged compressed content.");
        return text;
    }
}
