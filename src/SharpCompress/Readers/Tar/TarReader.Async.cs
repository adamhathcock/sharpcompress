using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common.Tar;
using SharpCompress.IO;

namespace SharpCompress.Readers.Tar;

public partial class TarReader
{
    /// <summary>
    /// Returns entries asynchronously for streams that only support async reads.
    /// Uses async decompression for compressed tar archives (gzip, bzip2, zstandard, etc.).
    /// </summary>
    protected override async IAsyncEnumerable<TarEntry> GetEntriesAsync(Stream stream)
    {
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

        // See GetEntries: check the compressed stream's trailer at the end of the archive.
        if (
            ChecksCompressedStreamEnd
            && await ReadToEndWithinLimitAsync(stream).ConfigureAwait(false)
        )
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async ValueTask<bool> ReadToEndWithinLimitAsync(Stream stream)
    {
        var buffer = new byte[16384];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxTrailingBytes)
            {
                return false;
            }
        }
        return true;
    }
}
