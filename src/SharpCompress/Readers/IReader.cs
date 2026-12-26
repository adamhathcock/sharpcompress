using System;
using System.IO;
using SharpCompress.Common;

namespace SharpCompress.Readers;

public interface IReader : IDisposable
{
    ArchiveType Type { get; }

    IEntry Entry { get; }

    /// <summary>
    /// Decompresses the current entry to the stream.  This cannot be called twice for the current entry.
    /// </summary>
    /// <param name="writableStream"></param>
    void WriteEntryTo(Stream writableStream);

    bool Cancelled { get; }
    void Cancel();

    /// <summary>
    /// Moves to the next entry by reading more data from the underlying stream.  This skips if data has not been read.
    /// </summary>
    /// <returns></returns>
    bool MoveToNextEntry();

    /// <summary>
    /// Opens the current entry as a stream that will decompress as it is read.
    /// Dispose the stream before advancing. Disposal normally skips unread data and
    /// can report an error. If <see cref="Cancelled"/> is true, stop reading.
    /// </summary>
    EntryStream OpenEntryStream();
}
