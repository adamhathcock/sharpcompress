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
    internal uint? SplitFileCrc { get; set; }

    internal override IEnumerable<FilePart> Parts => Part.AsEnumerable<FilePart>();

    internal override FileHeader FileHeader => Part.FileHeader;

    public override CompressionType CompressionType => CompressionType.Rar;

    /// <summary>
    /// The File's 32 bit CRC Hash
    /// </summary>
    /// <remarks>
    /// For a file split across volumes, the whole-file CRC, when present, is stored in the last
    /// volume. A reader from <c>RarArchive.ExtractAllEntries()</c> can report it immediately. A
    /// reader opened on the volume streams can report it once the entry has been extracted or
    /// skipped. Until then, or if the last header has no CRC, the result is null.
    /// </remarks>
    public override uint? Crc =>
        IsSplitAfter ? LastPartFileHeader?.StoredCrc ?? SplitFileCrc : base.Crc;

    /// <summary>
    /// The compressed file size
    /// </summary>
    public override long CompressedSize => Part.FileHeader.CompressedSize;

    /// <summary>
    /// The uncompressed file size
    /// </summary>
    public override long Size =>
        FileHeader.IsSizeUnknown && LastPartFileHeader is not null
            ? LastPartFileHeader.UncompressedSize
            : FileHeader.UncompressedSize;
}
