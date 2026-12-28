using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Xz;

public partial class XZFooter
{
    private readonly BinaryReader _reader;
    private static ReadOnlySpan<byte> _magicBytes => "YZ"u8;
    public long StreamStartPosition { get; private set; }
    public long BackwardSize { get; private set; }
    public byte[]? StreamFlags { get; private set; }

    public XZFooter(BinaryReader reader)
    {
        _reader = reader;
        StreamStartPosition = reader.BaseStream.Position;
    }

    public static XZFooter FromStream(Stream stream)
    {
        var footer = new XZFooter(new BinaryReader(stream, Encoding.UTF8, true));
        footer.Process();
        return footer;
    }

    public void Process()
    {
        var crc = _reader.ReadLittleEndianUInt32();
        var footerBytes = _reader.ReadBytesExact(6);
        var myCrc = Crc32.Compute(footerBytes);
        if (crc != myCrc)
        {
            throw new InvalidFormatException("Footer corrupt");
        }

        using (var stream = new MemoryStream(footerBytes))
        using (var reader = new BinaryReader(stream))
        {
            BackwardSize = (reader.ReadLittleEndianUInt32() + 1L) * 4;
            StreamFlags = reader.ReadBytes(2);
        }
        var magBy = _reader.ReadBytesExact(2);
        if (!magBy.AsSpan().SequenceEqual(_magicBytes))
        {
            throw new InvalidFormatException("Magic footer missing");
        }
    }
}
