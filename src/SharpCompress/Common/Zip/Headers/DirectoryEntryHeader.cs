using System;
using System.Buffers.Binary;
using System.IO;

namespace SharpCompress.Common.Zip.Headers;

internal partial class DirectoryEntryHeader : ZipFileEntry
{
    private const int FixedHeaderSize = 42; // Excludes the signature already read by the factory.

    public DirectoryEntryHeader(IArchiveEncoding archiveEncoding)
        : base(ZipHeaderType.DirectoryEntry, archiveEncoding) { }

    internal override void Read(BinaryReader reader)
    {
        Span<byte> header = stackalloc byte[FixedHeaderSize];
        ReadFixedHeader(reader, header);
        var (nameLength, extraLength, commentLength) = ParseFixedHeader(header);

        var name = reader.ReadBytes(nameLength);
        var extra = reader.ReadBytes(extraLength);
        var comment = reader.ReadBytes(commentLength);

        ProcessReadData(name, extra, comment);
    }

    private (ushort NameLength, ushort ExtraLength, ushort CommentLength) ParseFixedHeader(
        ReadOnlySpan<byte> header
    )
    {
        Version = BinaryPrimitives.ReadUInt16LittleEndian(header);
        VersionNeededToExtract = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(2));
        Flags = (HeaderFlags)BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(4));
        CompressionMethod = (ZipCompressionMethod)
            BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(6));
        OriginalLastModifiedTime = LastModifiedTime = BinaryPrimitives.ReadUInt16LittleEndian(
            header.Slice(8)
        );
        OriginalLastModifiedDate = LastModifiedDate = BinaryPrimitives.ReadUInt16LittleEndian(
            header.Slice(10)
        );
        Crc = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12));
        IsCrcAvailable = true;
        CompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16));
        UncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20));
        DiskNumberStart = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(30));
        InternalFileAttributes = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(32));
        ExternalFileAttributes = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(34));
        RelativeOffsetOfEntryHeader = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(38));
        return (
            BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(24)),
            BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(26)),
            BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(28))
        );
    }

    private void ProcessReadData(byte[] name, byte[] extra, byte[] comment)
    {
        //
        // For example: https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT
        //
        // Bit 11: Language encoding flag (EFS).  If this bit is set,
        //         the filename and comment fields for this file
        //         MUST be encoded using UTF-8. (see APPENDIX D)

        if ((Flags & HeaderFlags.Efs) != 0)
        {
            Name = ArchiveEncoding.Decode(name, EncodingType.UTF8);
            Comment = ArchiveEncoding.Decode(comment, EncodingType.UTF8);
        }
        else
        {
            Name = ArchiveEncoding.Decode(name);
            Comment = ArchiveEncoding.Decode(comment);
        }

        var (unicodePathExtra, zip64ExtraData, unixTimeExtra) = LoadExtra(extra);
        if (
            unicodePathExtra is not null
            && ArchiveEncoding.Forced is null
            && unicodePathExtra.TryGetUnicodeName(name, out var unicodeName)
        )
        {
            Name = unicodeName;
        }

        if (zip64ExtraData != null)
        {
            zip64ExtraData.Process(
                UncompressedSize,
                CompressedSize,
                RelativeOffsetOfEntryHeader,
                DiskNumberStart
            );

            if (CompressedSize == uint.MaxValue)
            {
                CompressedSize = zip64ExtraData.CompressedSize;
            }

            if (UncompressedSize == uint.MaxValue)
            {
                UncompressedSize = zip64ExtraData.UncompressedSize;
            }

            if (RelativeOffsetOfEntryHeader == uint.MaxValue)
            {
                RelativeOffsetOfEntryHeader = zip64ExtraData.RelativeOffsetOfEntryHeader;
            }
        }

        ApplyUnixTime(unixTimeExtra);
    }

    internal ushort Version { get; private set; }

    public ushort VersionNeededToExtract { get; set; }

    public long RelativeOffsetOfEntryHeader { get; set; }

    public ushort InternalFileAttributes { get; set; }

    public ushort DiskNumberStart { get; set; }
}
