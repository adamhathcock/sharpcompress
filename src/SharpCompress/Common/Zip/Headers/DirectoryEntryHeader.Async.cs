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
        var header = ArrayPool<byte>.Shared.Rent(ScratchSize);
        try
        {
            await reader.ReadBytesAsync(header, 0, FixedHeaderSize).ConfigureAwait(false);
            (nameLength, extraLength, commentLength) = ParseFixedHeader(
                header.AsSpan(0, FixedHeaderSize)
            );
            ApplyZip64(
                await ReadVariableFieldsAsync(
                        reader,
                        header,
                        nameLength,
                        extraLength,
                        commentLength
                    )
                    .ConfigureAwait(false)
            );
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }
    }
}
