using System;
using System.Buffers;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip.Headers;

internal partial class LocalEntryHeader
{
    internal override async ValueTask Read(AsyncBinaryReader reader)
    {
        ushort nameLength;
        ushort extraLength;
        var header = ArrayPool<byte>.Shared.Rent(FixedHeaderSize);
        try
        {
            await reader.ReadBytesAsync(header, 0, FixedHeaderSize).ConfigureAwait(false);
            (nameLength, extraLength) = ParseFixedHeader(header.AsSpan(0, FixedHeaderSize));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }
        var name = nameLength == 0 ? Array.Empty<byte>() : new byte[nameLength];
        var extra = extraLength == 0 ? Array.Empty<byte>() : new byte[extraLength];
        await reader.ReadBytesAsync(name, 0, nameLength).ConfigureAwait(false);
        await reader.ReadBytesAsync(extra, 0, extraLength).ConfigureAwait(false);

        ProcessReadData(name, extra);
    }
}
