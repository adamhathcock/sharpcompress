using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.IO;

internal static partial class SeekableSignatureScanner
{
    private const int BufferSize = 16 * 1024;

    internal delegate int MatchSignature(ReadOnlySpan<byte> candidate);

    // Returns the matched signature length and leaves the stream immediately after it.
    // The maximum offset is relative to the stream's position at entry, and is inclusive.
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public static async ValueTask<int> ScanAsync(
        Stream stream,
        int maxOffset,
        byte firstByte,
        int maxSignatureSize,
        MatchSignature match,
        CancellationToken cancellationToken,
        int maxBytes = int.MaxValue
    )
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var carried = 0;
            while (maxOffset >= 0)
            {
                var count = Math.Min(
                    maxBytes,
                    Math.Min(BufferSize, maxOffset + maxSignatureSize) - carried
                );
                var read =
                    count == 0
                        ? 0
                        : await stream
                            .ReadAsync(buffer, carried, count, cancellationToken)
                            .ConfigureAwait(false);
                maxBytes -= read;
                var matched = ScanBuffer(
                    stream,
                    buffer,
                    read,
                    firstByte,
                    maxSignatureSize,
                    match,
                    ref carried,
                    ref maxOffset
                );
                if (matched != 0 || read == 0)
                {
                    return matched;
                }
            }
            return 0;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static int ScanBuffer(
        Stream stream,
        byte[] buffer,
        int read,
        byte firstByte,
        int maxSignatureSize,
        MatchSignature match,
        ref int carried,
        ref int maxOffset
    )
    {
        var available = carried + read;
        // Defer partial candidates until the next read, unless the stream reached EOF.
        var searchable = read == 0 ? available : Math.Max(0, available - maxSignatureSize + 1);
        var candidates = Math.Min(maxOffset + 1, searchable);
        var candidateStarts = buffer.AsSpan(0, candidates);
        var offset = 0;
        while (offset < candidates)
        {
            var index = candidateStarts.Slice(offset).IndexOf(firstByte);
            if (index < 0)
            {
                break;
            }

            offset += index;
            var length = match(buffer.AsSpan(offset, available - offset));
            if (length != 0)
            {
                stream.Position -= available - offset - length;
                return length;
            }

            offset++;
        }

        maxOffset -= candidates;
        carried = available - candidates;
        Buffer.BlockCopy(buffer, candidates, buffer, 0, carried);
        return 0;
    }
}
