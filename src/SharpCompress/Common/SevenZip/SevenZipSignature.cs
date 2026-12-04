using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.SevenZip;

internal static partial class SevenZipSignature
{
    internal const int Size = 6;
    private const int MaxOffset = 8 * 1024 * 1024;
    private static ReadOnlySpan<byte> Bytes => [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];

    private static int Match(ReadOnlySpan<byte> candidate) =>
        candidate.StartsWith(Bytes) ? Size : 0;

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal static async ValueTask<bool> FindAsync(
        Stream stream,
        bool lookForHeader,
        CancellationToken cancellationToken
    )
    {
        if (lookForHeader && stream.CanSeek)
        {
            return await SeekableSignatureScanner
                    .ScanAsync(stream, MaxOffset, 0x37, Size, Match, cancellationToken)
                    .ConfigureAwait(false) != 0;
        }

        var signature = new byte[Size];
        await stream.ReadExactAsync(signature, 0, Size, cancellationToken).ConfigureAwait(false);
        return Match(signature) != 0;
    }
}
