using System;
using System.Collections.Generic;
using SharpCompress.Common.Options;

namespace SharpCompress.Common.SingleFile;

/// <summary>
/// The content of a compressed file. These formats store no name, time or easily available size.
/// </summary>
internal sealed class SingleFileEntry(SingleFilePart filePart, IReaderOptions readerOptions)
    : Entry(readerOptions)
{
    public override CompressionType CompressionType => filePart.CompressionType;

    public override uint? Crc => null;

    public override string Key => filePart.FilePartName;

    public override string? LinkTarget => null;

    public override long CompressedSize => 0;

    public override long Size => 0;

    public override DateTime? LastModifiedTime => null;

    public override DateTime? CreatedTime => null;

    public override DateTime? LastAccessedTime => null;

    public override DateTime? ArchivedTime => null;

    public override bool IsEncrypted => false;

    public override bool IsDirectory => false;

    public override bool IsSplitAfter => false;

    internal override IEnumerable<FilePart> Parts => [filePart];
}
