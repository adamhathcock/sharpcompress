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

        ReadVariableFields(reader, nameLength, extraLength, commentLength);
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
        OriginalLastModifiedTime = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(8));
        OriginalLastModifiedDate = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(10));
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

    protected override void ApplyZip64(ReadOnlySpan<byte> data)
    {
        var zip64ExtraData = new Zip64ExtendedInformationExtraField(data);
        // Applied once, while DiskNumberStart still holds the 16-bit header value.
        zip64ExtraData.Process(
            UncompressedSize,
            CompressedSize,
            RelativeOffsetOfEntryHeader,
            (ushort)DiskNumberStart
        );

        if (DiskNumberStart == ushort.MaxValue)
        {
            DiskNumberStart = zip64ExtraData.VolumeNumber;
        }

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

    internal ushort Version { get; private set; }

    public ushort VersionNeededToExtract { get; set; }

    public long RelativeOffsetOfEntryHeader { get; set; }

    public ushort InternalFileAttributes { get; set; }

    /// <summary>
    /// Zero-based number of the volume holding the local header, resolved from the Zip64 extra
    /// field when the 16-bit field holds the 0xFFFF sentinel.
    /// </summary>
    public uint DiskNumberStart { get; set; }
}
