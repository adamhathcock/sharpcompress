using System;
using System.Collections.Generic;
using System.IO;
using SharpCompress.Common.Options;
using SharpCompress.Readers;

namespace SharpCompress.Common.GZip;

public partial class GZipEntry : Entry
{
    private readonly GZipFilePart? _filePart;

    internal GZipEntry(GZipFilePart? filePart, IReaderOptions readerOptions)
        : base(readerOptions)
    {
        _filePart = filePart;
    }

    public override CompressionType CompressionType => CompressionType.GZip;

    /// <summary>
    /// The CRC from the last 8 bytes of the file, or 0 if the source can't seek. If the file has
    /// several members, this is only the CRC of the last one.
    /// </summary>
    public override long Crc => _filePart?.Crc ?? 0;

    internal override Stream WrapWithChecksumValidation(Stream source, ExtractionOptions options) =>
        _filePart?.WrapWithChecksumValidation(source, Key) ?? source;

    public override string? Key => _filePart?.FilePartName;

    public override string? LinkTarget => null;

    public override long CompressedSize => 0;

    /// <summary>
    /// The size, modulo 2^32, from the last 8 bytes of the file, or 0 if the source can't seek. If
    /// the file has several members, this is only the size of the last one: the total isn't known
    /// without decompressing everything.
    /// </summary>
    public override long Size => _filePart?.UncompressedSize ?? 0;

    public override DateTime? LastModifiedTime => _filePart?.DateModified;

    public override DateTime? CreatedTime => null;

    public override DateTime? LastAccessedTime => null;

    public override DateTime? ArchivedTime => null;

    public override bool IsEncrypted => false;

    public override bool IsDirectory => false;

    public override bool IsSplitAfter => false;

    internal override IEnumerable<FilePart> Parts => _filePart.Empty();
}
