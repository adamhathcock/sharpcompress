using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Xz;

public partial class XZHeader
{
    private readonly BinaryReader _reader;
    private readonly byte[] MagicHeader = { 0xFD, 0x37, 0x7A, 0x58, 0x5a, 0x00 };

    public CheckType BlockCheckType { get; private set; }
    public int BlockCheckSize => 4 << ((((int)BlockCheckType + 2) / 3) - 1);

    public XZHeader(BinaryReader reader) => _reader = reader;

    public static XZHeader FromStream(Stream stream)
    {
        var header = new XZHeader(new BinaryReader(stream, Encoding.UTF8, true));
        header.Process();
        return header;
    }

    /// <summary>
    /// Reads the header of a further stream after the footer of another one. Zero bytes in groups
    /// of four can lie in between (Stream Padding). Returns null when the input ends or other data follows.
    /// </summary>
    internal static XZHeader? FromConcatenatedStream(Stream stream)
    {
        var start = new byte[4];
        do
        {
            if (!stream.ReadFully(start))
            {
                return null;
            }
        } while (IsStreamPadding(start));

        var header = new XZHeader(new BinaryReader(stream, Encoding.UTF8, true));
        if (!header.IsMagicStart(start))
        {
            return null;
        }
        header.CheckMagicBytes([.. start, .. header._reader.ReadBytes(2)]);
        header.ProcessStreamFlags();
        return header;
    }

    private static bool IsStreamPadding(byte[] bytes) => bytes.All(b => b == 0);

    private bool IsMagicStart(byte[] bytes) =>
        bytes.AsSpan().SequenceEqual(MagicHeader.AsSpan(0, bytes.Length));

    public void Process()
    {
        CheckMagicBytes(_reader.ReadBytesExact(6));
        ProcessStreamFlags();
    }

    private void ProcessStreamFlags()
    {
        var streamFlags = _reader.ReadBytesExact(2);
        var crc = _reader.ReadLittleEndianUInt32();
        var calcCrc = Crc32.Compute(streamFlags);
        if (crc != calcCrc)
        {
            throw new InvalidFormatException("Stream header corrupt");
        }

        BlockCheckType = (CheckType)(streamFlags[1] & 0x0F);
        var futureUse = (byte)(streamFlags[1] & 0xF0);
        if (futureUse != 0 || streamFlags[0] != 0)
        {
            throw new InvalidFormatException("Unknown XZ Stream Version");
        }
    }

    private void CheckMagicBytes(byte[] header)
    {
        if (!header.SequenceEqual(MagicHeader))
        {
            throw new InvalidFormatException("Invalid XZ Stream");
        }
    }
}
