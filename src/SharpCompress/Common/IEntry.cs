using System;
using SharpCompress.Common.Options;

namespace SharpCompress.Common;

public interface IEntry
{
    CompressionType CompressionType { get; }

    /// <summary>Local archive time, or null when unavailable.</summary>
    DateTime? ArchivedTime { get; }
    long CompressedSize { get; }

    /// <summary>Stored entry CRC, including zero, or null when unavailable.</summary>
    uint? Crc { get; }

    /// <summary>Local creation time, or null when unavailable.</summary>
    DateTime? CreatedTime { get; }
    string? Key { get; }
    string? LinkTarget { get; }
    bool IsDirectory { get; }
    bool IsEncrypted { get; }
    bool IsSplitAfter { get; }
    bool IsSolid { get; }
    int VolumeIndexFirst { get; }
    int VolumeIndexLast { get; }

    /// <summary>Local last access time, or null when unavailable.</summary>
    DateTime? LastAccessedTime { get; }

    /// <summary>Local last modification time, or null when unavailable.</summary>
    DateTime? LastModifiedTime { get; }
    long Size { get; }
    int? Attrib { get; }

    /// <summary>
    /// The options used when opening this entry's source (reader or archive).
    /// </summary>
    IReaderOptions Options { get; }
}
