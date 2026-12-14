using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Common.GZip;
using SharpCompress.Common.Options;
using SharpCompress.Common.Tar;

namespace SharpCompress.Common.Arc;

public class ArcEntry : Entry
{
    private readonly ArcFilePart? _filePart;

    internal ArcEntry(ArcFilePart? filePart, IReaderOptions readerOptions)
        : base(readerOptions)
    {
        _filePart = filePart;
        // The forward-only reader reuses its header for the next entry.
        if (filePart?.Header.DateTime is { } time && time != DateTime.MinValue)
        {
            LastModifiedTime = time;
        }
    }

    public override long Crc
    {
        get
        {
            if (_filePart == null)
            {
                return 0;
            }
            return _filePart.Header.Crc16;
        }
    }

    internal override ChecksumDescriptor Checksum =>
        _filePart is not null && _filePart.Header.CompressionMethod != CompressionType.Unknown
            ? new ChecksumDescriptor(ChecksumKind.Crc16Arc, _filePart.Header.Crc16, true)
            : default;

    public override string? Key => _filePart?.Header.Name;

    public override string? LinkTarget => null;

    public override long CompressedSize => _filePart?.Header.CompressedSize ?? 0;

    public override CompressionType CompressionType =>
        _filePart?.Header.CompressionMethod ?? CompressionType.Unknown;

    public override long Size => throw new NotImplementedException();

    public override DateTime? LastModifiedTime { get; }

    public override DateTime? CreatedTime => null;

    public override DateTime? LastAccessedTime => null;

    public override DateTime? ArchivedTime => null;

    public override bool IsEncrypted => false;

    public override bool IsDirectory => false;

    public override bool IsSplitAfter => false;

    internal override IEnumerable<FilePart> Parts => _filePart.Empty();
}
