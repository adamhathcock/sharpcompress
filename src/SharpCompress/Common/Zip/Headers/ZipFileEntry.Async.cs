using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip.Headers;

internal abstract partial class ZipFileEntry
{
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    protected async ValueTask ReadVariableFieldsAsync(
        AsyncBinaryReader reader,
        byte[] scratch,
        int nameLength,
        int extraLength,
        int commentLength = 0
    )
    {
        var length = nameLength + extraLength + commentLength;
        var fields = length <= scratch.Length ? scratch : new byte[length];
        await reader.ReadBytesAsync(fields, 0, length).ConfigureAwait(false);
        DecodeFields(fields.AsSpan(0, length), nameLength, extraLength, fields);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal async ValueTask<PkwareTraditionalEncryptionData> ComposeEncryptionDataAsync(
        Stream archiveStream,
        CancellationToken cancellationToken = default
    )
    {
        ThrowHelper.ThrowIfNull(archiveStream);

        var buffer = new byte[12];
        await archiveStream.ReadFullyAsync(buffer, cancellationToken).ConfigureAwait(false);

        var encryptionData = PkwareTraditionalEncryptionData.ForRead(Password!, this, buffer);

        return encryptionData;
    }
}
