using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common.Arc;

public class ArcEntryHeader
{
    public IArchiveEncoding ArchiveEncoding { get; }
    public CompressionType CompressionMethod { get; private set; }
    public string? Name { get; private set; }
    public long CompressedSize { get; private set; }
    public DateTime DateTime { get; private set; }
    public int Crc16 { get; private set; }
    public long OriginalSize { get; private set; }
    public long DataStartPosition { get; private set; }

    public ArcEntryHeader(IArchiveEncoding archiveEncoding)
    {
        this.ArchiveEncoding = archiveEncoding;
    }

    public ArcEntryHeader? ReadHeader(Stream stream)
    {
        byte[] headerBytes = new byte[29];
        if (!stream.ReadFully(headerBytes) || IsEndOfArchive(headerBytes))
        {
            return null;
        }
        DataStartPosition = stream.Position;
        return LoadFrom(headerBytes);
    }

    public async ValueTask<ArcEntryHeader?> ReadHeaderAsync(
        Stream stream,
        CancellationToken cancellationToken = default
    )
    {
        byte[] headerBytes = new byte[29];
        if (
            !await stream.ReadFullyAsync(headerBytes, cancellationToken).ConfigureAwait(false)
            || IsEndOfArchive(headerBytes)
        )
        {
            return null;
        }
        DataStartPosition = stream.Position;
        return LoadFrom(headerBytes);
    }

    public ArcEntryHeader LoadFrom(byte[] headerBytes)
    {
        CompressionMethod = GetCompressionType(headerBytes[1]);

        // Read name: a NUL-terminated 13-byte field at offset 2 (an 8.3 name plus terminator).
        // Search only that field, so a zero method byte or a zero in a later field cannot
        // produce a negative or overlong length.
        int nameEnd = Array.IndexOf(headerBytes, (byte)0, 2, 13);
        Name = Encoding.UTF8.GetString(headerBytes, 2, nameEnd >= 0 ? nameEnd - 2 : 12);

        int offset = 15;
        CompressedSize = BitConverter.ToUInt32(headerBytes, offset);
        offset += 4;
        // ARC stores the DOS date word first, followed by the DOS time word.
        var date = BinaryPrimitives.ReadUInt16LittleEndian(headerBytes.AsSpan(offset));
        var time = BinaryPrimitives.ReadUInt16LittleEndian(headerBytes.AsSpan(offset + 2));
        DateTime = Utility.DosDateToDateTime(date, time, useFallback: false);
        offset += 4;
        Crc16 = BitConverter.ToUInt16(headerBytes, offset);
        offset += 2;
        OriginalSize = BitConverter.ToUInt32(headerBytes, offset);
        return this;
    }

    // Method 0 marks the end of the archive; that header has no name, sizes or data.
    private static bool IsEndOfArchive(byte[] headerBytes) => headerBytes[1] == 0;

    private CompressionType GetCompressionType(byte value)
    {
        return value switch
        {
            1 or 2 => CompressionType.None,
            3 => CompressionType.Packed,
            4 => CompressionType.Squeezed,
            5 or 6 or 7 or 8 => CompressionType.Crunched,
            9 => CompressionType.Squashed,
            10 => CompressionType.Crushed,
            11 => CompressionType.Distilled,
            _ => CompressionType.Unknown,
        };
    }

    /// <summary>Convert Unix seconds to UTC. ARC headers use DOS date and time words instead.</summary>
    public static DateTime ConvertToDateTime(long rawDateTime) =>
        DateTimeOffset.FromUnixTimeSeconds(rawDateTime).UtcDateTime;
}
