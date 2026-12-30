using System;
using System.Collections.Generic;
using SharpCompress.Common.Options;

namespace SharpCompress.Common.Cab;

public class CabEntry : Entry
{
    // Read-only, hidden, system and archive. The other bits have a meaning of their own in cabinets.
    private const int WindowsAttributeMask = 0x27;

    private readonly CabFilePart _filePart;

    internal CabEntry(CabFilePart filePart, IReaderOptions readerOptions)
        : base(readerOptions)
    {
        _filePart = filePart;
        IsSolid = Header.Offset != 0 && Header.Folder.Method != CabCompressionMethod.None;
    }

    private CabFileHeader Header => _filePart.Header;

    /// <summary>
    /// Always null. Cabinets have checksums for blocks of data, but not for files.
    /// </summary>
    public override uint? Crc => null;

    public override string? Key => Header.Name;

    public override string? LinkTarget => null;

    /// <summary>
    /// Always zero. The files of a folder are compressed together.
    /// </summary>
    public override long CompressedSize => 0;

    public override CompressionType CompressionType =>
        Header.Folder.Method switch
        {
            CabCompressionMethod.None => CompressionType.None,
            CabCompressionMethod.MsZip => CompressionType.Deflate,
            CabCompressionMethod.Lzx => CompressionType.Lzx,
            _ => CompressionType.Unknown,
        };

    public override long Size => Header.Size;

    public override DateTime? LastModifiedTime =>
        Header.Modified == DateTime.MinValue ? null : Header.Modified;

    public override DateTime? CreatedTime => null;

    public override DateTime? LastAccessedTime => null;

    public override DateTime? ArchivedTime => null;

    public override bool IsEncrypted => false;

    public override bool IsDirectory => false;

    public override bool IsSplitAfter => Header.ContinuedToNext;

    public override int? Attrib => Header.Attributes & WindowsAttributeMask;

    internal override IEnumerable<FilePart> Parts => [_filePart];
}
