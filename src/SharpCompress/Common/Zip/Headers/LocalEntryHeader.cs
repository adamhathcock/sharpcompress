using System.IO;

namespace SharpCompress.Common.Zip.Headers;

internal partial class LocalEntryHeader : ZipFileEntry
{
    public LocalEntryHeader(IArchiveEncoding archiveEncoding)
        : base(ZipHeaderType.LocalEntry, archiveEncoding) { }

    internal override void Read(BinaryReader reader)
    {
        Version = reader.ReadUInt16();
        Flags = (HeaderFlags)reader.ReadUInt16();
        CompressionMethod = (ZipCompressionMethod)reader.ReadUInt16();
        OriginalLastModifiedTime = LastModifiedTime = reader.ReadUInt16();
        OriginalLastModifiedDate = LastModifiedDate = reader.ReadUInt16();
        Crc = reader.ReadUInt32();
        IsCrcAvailable = !UsesDataDescriptor;
        CompressedSize = reader.ReadUInt32();
        UncompressedSize = reader.ReadUInt32();
        var nameLength = reader.ReadUInt16();
        var extraLength = reader.ReadUInt16();
        var name = reader.ReadBytes(nameLength);
        var extra = reader.ReadBytes(extraLength);

        ProcessReadData(name, extra);
    }

    private void ProcessReadData(byte[] name, byte[] extra)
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
        }
        else
        {
            Name = ArchiveEncoding.Decode(name);
        }

        var (unicodePathExtra, zip64ExtraData, unixTimeExtra) = LoadExtra(extra);
        if (unicodePathExtra is not null && ArchiveEncoding.Forced is null)
        {
            Name = unicodePathExtra.UnicodeName;
        }

        // Remember ZIP64 before the extra field replaces size sentinels with values
        // that may be small (or zero placeholders). Descriptor width must not depend
        // on those values, nor on Version, which other compression methods also raise.
        UsesZip64Sizes =
            CompressedSize == uint.MaxValue
            || UncompressedSize == uint.MaxValue
            || zip64ExtraData is not null;

        if (zip64ExtraData != null)
        {
            zip64ExtraData.Process(UncompressedSize, CompressedSize, 0, 0);

            if (CompressedSize == uint.MaxValue)
            {
                CompressedSize = zip64ExtraData.CompressedSize;
            }
            if (UncompressedSize == uint.MaxValue)
            {
                UncompressedSize = zip64ExtraData.UncompressedSize;
            }
        }

        ApplyUnixTime(unixTimeExtra);
    }

    internal ushort Version { get; private set; }

    /// <summary>
    /// Whether the local header declares ZIP64 sizes, requiring 8-byte descriptor sizes
    /// even for small entries (APPNOTE 4.3.9.2).
    /// </summary>
    internal bool UsesZip64Sizes { get; private set; }
}
