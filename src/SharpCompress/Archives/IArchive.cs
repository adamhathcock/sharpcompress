using System;
using System.Collections.Generic;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SharpCompress.Archives;

public interface IArchive : IDisposable
{
    IEnumerable<IArchiveEntry> Entries { get; }
    IEnumerable<IVolume> Volumes { get; }

    ArchiveType Type { get; }

    /// <summary>
    /// The options used when opening this archive.
    /// </summary>
    ReaderOptions ReaderOptions { get; }

    /// <summary>
    /// Opens a sequential reader for a solid archive or any 7z archive.
    /// Avoid concurrent extraction and dispose the reader before closing the archive.
    /// </summary>
    IReader ExtractAllEntries();

    /// <summary>
    /// Whether entries share compression history. A 7z archive can be solid or non-solid.
    /// </summary>
    bool IsSolid { get; }

    /// <summary>
    /// This checks to see if all the known entries have IsComplete = true
    /// </summary>
    bool IsComplete { get; }

    /// <summary>
    /// The total size of the files compressed in the archive.
    /// </summary>
    long TotalSize { get; }

    /// <summary>
    /// The total size of the files as uncompressed in the archive.
    /// </summary>
    long TotalUncompressedSize { get; }

    /// <summary>
    /// Returns whether the archive is encrypted.
    /// </summary>
    bool IsEncrypted { get; }
}
