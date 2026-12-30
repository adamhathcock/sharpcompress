using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Xz;

public partial class XZIndexRecord
{
    public static async ValueTask<XZIndexRecord> FromBinaryReaderAsync(
        BinaryReader br,
        CancellationToken cancellationToken = default
    )
    {
        using var reader = new AsyncBinaryReader(br.BaseStream, leaveOpen: true);
        return await ReadRecordAsync(reader, cancellationToken).ConfigureAwait(false);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    internal static async ValueTask<XZIndexRecord> ReadRecordAsync(
        AsyncBinaryReader br,
        CancellationToken cancellationToken
    )
    {
        var record = new XZIndexRecord();
        record.UnpaddedSize = await br.ReadXZIntegerAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        record.UncompressedSize = await br.ReadXZIntegerAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return record;
    }
}
