using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SharpCompress.Archives;

public interface IAsyncArchive : IAsyncDisposable
{
    IAsyncEnumerable<IArchiveEntry> EntriesAsync { get; }
    IAsyncEnumerable<IVolume> VolumesAsync { get; }

    ArchiveType Type { get; }

    /// <summary>
    /// Opens a sequential reader for a solid archive or any 7z archive.
    /// Avoid concurrent extraction and dispose the reader before closing the archive.
    /// </summary>
    ValueTask<IAsyncReader> ExtractAllEntriesAsync();

    /// <summary>
    /// Whether entries share compression history. A 7z archive can be solid or non-solid.
    /// </summary>
    ValueTask<bool> IsSolidAsync();

    /// <summary>
    /// This checks to see if all the known entries have IsComplete = true
    /// </summary>
    ValueTask<bool> IsCompleteAsync();

    /// <summary>
    /// The total size of the files compressed in the archive.
    /// </summary>
    ValueTask<long> TotalSizeAsync();

    /// <summary>
    /// The total size of the files as uncompressed in the archive.
    /// </summary>
    ValueTask<long> TotalUncompressedSizeAsync();

    /// <summary>
    /// Returns whether the archive is encrypted.
    /// </summary>
    ValueTask<bool> IsEncryptedAsync();
}
