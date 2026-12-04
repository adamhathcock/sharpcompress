using System;
using System.Buffers;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip.Headers;

internal partial class DirectoryEntryHeader
{
    internal override async ValueTask Read(AsyncBinaryReader reader)
    {
        ushort nameLength;
        ushort extraLength;
        ushort commentLength;
        var header = ArrayPool<byte>.Shared.Rent(FixedHeaderSize);
        try
        {
            await reader.ReadBytesAsync(header, 0, FixedHeaderSize).ConfigureAwait(false);
            (nameLength, extraLength, commentLength) = ParseFixedHeader(
                header.AsSpan(0, FixedHeaderSize)
            );
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }
        var name = nameLength == 0 ? Array.Empty<byte>() : new byte[nameLength];
        var extra = extraLength == 0 ? Array.Empty<byte>() : new byte[extraLength];
        var comment = commentLength == 0 ? Array.Empty<byte>() : new byte[commentLength];
        await reader.ReadBytesAsync(name, 0, nameLength).ConfigureAwait(false);
        await reader.ReadBytesAsync(extra, 0, extraLength).ConfigureAwait(false);
        await reader.ReadBytesAsync(comment, 0, commentLength).ConfigureAwait(false);

        ProcessReadData(name, extra, comment);
    }
}
