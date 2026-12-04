using System.IO;

namespace SharpCompress.Common.Zip.Headers;

internal partial class DirectoryEntryHeader : ZipFileEntry
{
    public DirectoryEntryHeader(IArchiveEncoding archiveEncoding)
        : base(ZipHeaderType.DirectoryEntry, archiveEncoding) { }

    internal override void Read(BinaryReader reader)
    {
        Version = reader.ReadUInt16();
        VersionNeededToExtract = reader.ReadUInt16();
        Flags = (HeaderFlags)reader.ReadUInt16();
        CompressionMethod = (ZipCompressionMethod)reader.ReadUInt16();
        OriginalLastModifiedTime = LastModifiedTime = reader.ReadUInt16();
        OriginalLastModifiedDate = LastModifiedDate = reader.ReadUInt16();
        Crc = reader.ReadUInt32();
        IsCrcAvailable = true;
        CompressedSize = reader.ReadUInt32();
        UncompressedSize = reader.ReadUInt32();
        var nameLength = reader.ReadUInt16();
        var extraLength = reader.ReadUInt16();
        var commentLength = reader.ReadUInt16();
        DiskNumberStart = reader.ReadUInt16();
        InternalFileAttributes = reader.ReadUInt16();
        ExternalFileAttributes = reader.ReadUInt32();
        RelativeOffsetOfEntryHeader = reader.ReadUInt32();

        var name = reader.ReadBytes(nameLength);
        var extra = reader.ReadBytes(extraLength);
        var comment = reader.ReadBytes(commentLength);

        ProcessReadData(name, extra, comment);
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
        if (unicodePathExtra is not null && ArchiveEncoding.Forced is null)
        {
            Name = unicodePathExtra.UnicodeName;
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
