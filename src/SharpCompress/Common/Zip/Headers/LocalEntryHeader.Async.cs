using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip.Headers;

internal partial class LocalEntryHeader
{
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal override async ValueTask Read(AsyncBinaryReader reader)
    {
        ushort nameLength;
        ushort extraLength;
        var header = ArrayPool<byte>.Shared.Rent(ScratchSize);
        try
        {
            await reader.ReadBytesAsync(header, 0, FixedHeaderSize).ConfigureAwait(false);
            (nameLength, extraLength) = ParseFixedHeader(header.AsSpan(0, FixedHeaderSize));
            await ReadVariableFieldsAsync(reader, header, nameLength, extraLength)
                .ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }
    }
}
