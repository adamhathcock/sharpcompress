using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Rar.Headers;

internal partial class MarkHeader
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public static async ValueTask<MarkHeader> ReadAsync(
        Stream stream,
        bool leaveStreamOpen,
        bool lookForHeader,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            var recordingCapacity = (stream as SharpCompressStream)?.RecordingBufferCapacity;
            if (lookForHeader && (recordingCapacity.HasValue || CanReadAhead(stream)))
            {
                // A reader probing a forward-only stream must still be able to rewind on failure.
                var size = await SeekableSignatureScanner
                    .ScanAsync(
                        stream,
                        MaxSfxOffset,
                        SignatureStart,
                        MaxSignatureSize,
                        Match,
                        cancellationToken,
                        recordingCapacity ?? SfxProbeSize
                    )
                    .ConfigureAwait(false);
                if (size != 0)
                {
                    return new MarkHeader(size == MaxSignatureSize);
                }
            }
            else
            {
                // Without read-ahead, leave the stream exactly after the marker.
                var maxOffset = lookForHeader ? MaxSfxOffset : 0;
                var buffer = new byte[MaxSignatureSize];
                var length = 0;
                for (var offset = 0; offset - length <= maxOffset; offset++)
                {
                    if (
                        await stream
                            .ReadAsync(buffer, length, 1, cancellationToken)
                            .ConfigureAwait(false) != 1
                    )
                    {
                        throw new IncompleteArchiveException("Unexpected end of stream.");
                    }

                    // The first byte cannot occur elsewhere in a marker. It starts a new candidate.
                    if (buffer[length] == SignatureStart)
                    {
                        buffer[0] = SignatureStart;
                        length = 1;
                    }
                    else if (length != 0)
                    {
                        length++;
                        var candidate = buffer.AsSpan(0, length);
                        var size = Match(candidate);
                        if (size != 0)
                        {
                            return new MarkHeader(size == MaxSignatureSize);
                        }
                        if (!IsPartialMatch(candidate))
                        {
                            length = 0;
                        }
                    }
                }
            }
        }
        catch (Exception e)
        {
            if (!leaveStreamOpen)
            {
#if SYNC_ONLY
                stream.Dispose();
#else
                await stream.DisposeAsyncCompat().ConfigureAwait(false);
#endif
            }
            throw new InvalidFormatException("Error trying to read rar signature.", e);
        }

        throw new InvalidFormatException("Rar signature not found");
    }
}
