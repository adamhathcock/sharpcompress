using System;
using System.Collections.Generic;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Common.Rar;
using SharpCompress.Common.Rar.Headers;

namespace SharpCompress.Readers.Rar;

public class RarReaderEntry : RarEntry
{
    internal RarReaderEntry(bool solid, RarFilePart part, IReaderOptions readerOptions)
        : base(readerOptions)
    {
        Part = part;
        IsSolid = solid;
    }

    internal RarFilePart Part { get; }

    /// <summary>
    /// Header of the last part of a file split across volumes, set by the multi-volume reader
    /// when it reaches that part while reading the entry's data.
    /// </summary>
    internal FileHeader? LastPartFileHeader { get; set; }

    /// <summary>
    /// CRC of the whole file for a file split across volumes, when it is known before the reader
    /// reaches the last part: <c>RarArchive.ExtractAllEntries()</c> has already read every volume.
    /// </summary>
    internal long? SplitFileCrc { get; set; }

    internal override IEnumerable<FilePart> Parts => Part.AsEnumerable<FilePart>();

    internal override FileHeader FileHeader => Part.FileHeader;

    public override CompressionType CompressionType => CompressionType.Rar;

    /// <summary>
    /// The File's 32 bit CRC Hash
    /// </summary>
    /// <remarks>
    /// For a file split across volumes, only the header in the last volume holds the CRC of the
    /// whole file; the earlier headers hold the CRC of the packed data in their own volume.
    /// A reader from <c>RarArchive.ExtractAllEntries()</c> reports the CRC of the whole file from
    /// the start, because the archive has already read every volume. A reader opened on the
    /// volume streams reaches the last header while it reads the entry's data, so for a split
    /// file this is the CRC of the whole file once the entry has been extracted or skipped.
    /// Before that it is the value from the first part's header.
    /// </remarks>
    public override long Crc =>
        LastPartFileHeader is not null
            ? BitConverter.ToUInt32(LastPartFileHeader.FileCrc.NotNull(), 0)
            : SplitFileCrc ?? base.Crc;

    /// <summary>
    /// The compressed file size
    /// </summary>
    public override long CompressedSize => Part.FileHeader.CompressedSize;

    /// <summary>
    /// The uncompressed file size
    /// </summary>
    public override long Size => Part.FileHeader.UncompressedSize;
}
