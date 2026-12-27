using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Crypto;

namespace SharpCompress.Common.Arj.Headers;

public partial class ArjMainHeader : ArjHeader
{
    public ArchiveEncoding ArchiveEncoding { get; }

    public int ArchiverVersionNumber { get; private set; }
    public int MinVersionToExtract { get; private set; }
    public HostOS HostOs { get; private set; }
    public int SecurityVersion { get; private set; }
    public DosDateTime CreationDateTime { get; private set; } = new DosDateTime(0);
    public long CompressedSize { get; private set; }
    public long ArchiveSize { get; private set; }
    public long SecurityEnvelope { get; private set; }
    public int FileSpecPosition { get; private set; }
    public int SecurityEnvelopeLength { get; private set; }
    public int EncryptionVersion { get; private set; }
    public int LastChapter { get; private set; }

    public int ArjProtectionFactor { get; private set; }
    public int Flags2 { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Comment { get; private set; } = string.Empty;

    public ArjMainHeader(ArchiveEncoding archiveEncoding)
        : base(ArjHeaderType.MainHeader)
    {
        ArchiveEncoding = archiveEncoding
            ?? throw new ArgumentNullException(nameof(archiveEncoding));
    }

    public override ArjHeader? Read(Stream reader)
    {
        var body = ReadHeader(reader);
        ReadExtendedHeaders(reader);
        return LoadFrom(body);
    }

    // ReadAsync moved to ArjMainHeader.Async.cs

    public ArjMainHeader LoadFrom(byte[] headerBytes)
    {
        var offset = 1;

        byte ReadByte()
        {
            if (offset >= headerBytes.Length)
            {
                throw new IncompleteArchiveException("Unexpected end of stream.");
            }
            return (byte)(headerBytes[offset++] & 0xFF);
        }

        int ReadInt16()
        {
            if (offset + 1 >= headerBytes.Length)
            {
                throw new IncompleteArchiveException("Unexpected end of stream.");
            }
            var v = headerBytes[offset] & 0xFF | (headerBytes[offset + 1] & 0xFF) << 8;
            offset += 2;
            return v;
        }

        long ReadInt32()
        {
            if (offset + 3 >= headerBytes.Length)
            {
                throw new IncompleteArchiveException("Unexpected end of stream.");
            }
            long v =
                headerBytes[offset] & 0xFF
                | (headerBytes[offset + 1] & 0xFF) << 8
                | (headerBytes[offset + 2] & 0xFF) << 16
                | (headerBytes[offset + 3] & 0xFF) << 24;
            offset += 4;
            return v;
        }
        static string ReadNullTerminatedString(byte[] bytes, int start)
        {
            if (start >= bytes.Length)
            {
                return string.Empty;
            }

            var remaining = bytes.AsSpan(start);
            var terminator = remaining.IndexOf((byte)0);
            var length = terminator < 0 ? remaining.Length : terminator;

            // Preserve the original one-to-one mapping from each byte to a character.
#if NET5_0_OR_GREATER
            return Encoding.Latin1.GetString(remaining.Slice(0, length));
#else
            return Encoding.GetEncoding(28591).GetString(bytes, start, length);
#endif
        }

        ArchiverVersionNumber = ReadByte();
        MinVersionToExtract = ReadByte();

        var hostOsByte = ReadByte();
        HostOs = hostOsByte <= 11 ? (HostOS)hostOsByte : HostOS.Unknown;

        Flags = ReadByte();
        SecurityVersion = ReadByte();
        FileType = FileTypeFromByte(ReadByte());

        offset++; // skip reserved

        CreationDateTime = new DosDateTime(ReadInt32(), HostOs);
        CompressedSize = ReadInt32();
        ArchiveSize = ReadInt32();

        SecurityEnvelope = ReadInt32();
        FileSpecPosition = ReadInt16();
        SecurityEnvelopeLength = ReadInt16();

        EncryptionVersion = ReadByte();
        LastChapter = ReadByte();

        Name = ReadNullTerminatedString(headerBytes, offset);
        Comment = ReadNullTerminatedString(headerBytes, offset + 1 + Name.Length);

        return this;
    }
}
