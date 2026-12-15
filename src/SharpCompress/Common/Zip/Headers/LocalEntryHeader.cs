using System;
using System.Buffers.Binary;
using System.IO;

namespace SharpCompress.Common.Zip.Headers;

internal partial class LocalEntryHeader : ZipFileEntry
{
    private const int FixedHeaderSize = 26; // Excludes the signature already read by the factory.

    public LocalEntryHeader(IArchiveEncoding archiveEncoding)
        : base(ZipHeaderType.LocalEntry, archiveEncoding) { }

    internal override void Read(BinaryReader reader)
    {
        Span<byte> header = stackalloc byte[FixedHeaderSize];
        ReadFixedHeader(reader, header);
        var (nameLength, extraLength) = ParseFixedHeader(header);
        ReadVariableFields(reader, nameLength, extraLength);
    }

    private (ushort NameLength, ushort ExtraLength) ParseFixedHeader(ReadOnlySpan<byte> header)
    {
        Version = BinaryPrimitives.ReadUInt16LittleEndian(header);
        Flags = (HeaderFlags)BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(2));
        CompressionMethod = (ZipCompressionMethod)
            BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(4));
        OriginalLastModifiedTime = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(6));
        OriginalLastModifiedDate = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(8));
        Crc = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(10));
        IsCrcAvailable = !UsesDataDescriptor;
        CompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(14));
        UncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(18));
        // Remember sentinels before replacing them: descriptor width does not
        // depend on the actual sizes or on the compression method's version.
        UsesZip64Sizes = CompressedSize == uint.MaxValue || UncompressedSize == uint.MaxValue;
        return (
            BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(22)),
            BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(24))
        );
    }

    protected override void ApplyZip64(ReadOnlySpan<byte> data)
    {
        UsesZip64Sizes = true;
        var zip64ExtraData = new Zip64ExtendedInformationExtraField(data);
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

    internal ushort Version { get; private set; }

    /// <summary>
    /// Whether the local header declares ZIP64 sizes, requiring 8-byte descriptor sizes
    /// even for small entries (APPNOTE 4.3.9.2).
    /// </summary>
    internal bool UsesZip64Sizes { get; private set; }
}
