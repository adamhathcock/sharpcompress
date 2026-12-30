using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Tar;
using SharpCompress.IO;

namespace SharpCompress.Readers.Tar;

public partial class TarReader
{
    /// <summary>
    /// Enumerate TAR entries and check the wrapper trailer on normal completion.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    protected override async IAsyncEnumerable<TarEntry> GetEntriesAsync(Stream stream)
    {
        if (compressionType != CompressionType.None)
        {
            decoder = stream;
        }
        var entries = TarEntry.GetEntriesAsync(
            StreamingMode.Streaming,
            stream,
            compressionType,
            Options.ArchiveEncoding,
            Options
        );
        await foreach (var entry in entries.ConfigureAwait(false))
        {
            yield return entry;
        }

        // Stopping early skips this block. Reader disposal still owns the decoder.
        if (decoder is null)
        {
            yield break;
        }
        bool reachedEnd;
        try
        {
            reachedEnd =
                ChecksCompressedStreamEnd
                && await ReadToEndWithinLimitAsync(stream, CurrentMoveCancellationToken)
                    .ConfigureAwait(false);
        }
        catch
        {
            try
            {
                await TakeDecoder(false)!.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Preserve the original read failure or cancellation.
            }
            throw;
        }
        await TakeDecoder(reachedEnd)!.DisposeAsync().ConfigureAwait(false);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private static async ValueTask<bool> ReadToEndWithinLimitAsync(
        Stream stream,
        CancellationToken cancellationToken
    )
    {
        const int chunkSize = 16 * 1024;
        var buffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        try
        {
            // One extra byte distinguishes EOF exactly at the limit from a longer tail.
            var remaining = MaxTrailingBytes + 1;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await stream
                    .ReadAsync(buffer, 0, Math.Min(remaining, chunkSize), cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (read == 0)
                {
                    return true;
                }
                remaining -= read;
            }
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
