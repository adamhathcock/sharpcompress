using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.Readers;

public interface IAsyncReader : IAsyncDisposable
{
    ArchiveType Type { get; }

    IEntry Entry { get; }

    /// <summary>
    /// Decompresses the current entry to the stream asynchronously.  This cannot be called twice for the current entry.
    /// </summary>
    /// <param name="writableStream"></param>
    /// <param name="cancellationToken"></param>
    ValueTask WriteEntryToAsync(
        Stream writableStream,
        CancellationToken cancellationToken = default
    );

    bool Cancelled { get; }
    void Cancel();

    /// <summary>
    /// Moves to the next entry asynchronously by reading more data from the underlying stream.  This skips if data has not been read.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    ValueTask<bool> MoveToNextEntryAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens the current entry asynchronously as a stream that will decompress as it is read.
    /// Dispose the stream before advancing. Disposal normally skips unread data and
    /// can report an error. If <see cref="Cancelled"/> is true, stop reading.
    /// </summary>
    /// <param name="cancellationToken"></param>
    ValueTask<EntryStream> OpenEntryStreamAsync(CancellationToken cancellationToken = default);
}
