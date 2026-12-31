using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Common.Zip.Headers;

namespace SharpCompress.Writers.Zip;

internal class ZipCentralDirectoryEntry
{
    internal const uint DefaultExternalAttributes = 0x81000000;

    private readonly ZipCompressionMethod compression;
    private readonly string fileName;
    private readonly IArchiveEncoding archiveEncoding;

    public ZipCentralDirectoryEntry(
        ZipCompressionMethod compression,
        string fileName,
        ulong headerOffset,
        IArchiveEncoding archiveEncoding
    )
    {
        this.compression = compression;
        this.fileName = fileName;
        HeaderOffset = headerOffset;
        this.archiveEncoding = archiveEncoding;
    }

    internal DateTime? ModificationTime { get; set; }
    internal string? Comment { get; set; }
    internal byte HostSystem { get; set; }

    // Normal/readable
    internal uint ExternalAttributes { get; set; } = DefaultExternalAttributes;
    internal uint Crc { get; set; }
    internal ulong Compressed { get; set; }
    internal ulong Decompressed { get; set; }
    internal uint Zip64HeaderOffset { get; set; }
    internal ulong HeaderOffset { get; }
    internal bool UsesDataDescriptor { get; set; }
    internal bool UsesZip64 { get; set; }
    internal ZipEncryptionType EncryptionType { get; set; }
    internal WinzipAesKeySize? AesKeySize =>
        EncryptionType switch
        {
            ZipEncryptionType.Aes128 => WinzipAesKeySize.KeySize128,
            ZipEncryptionType.Aes256 => WinzipAesKeySize.KeySize256,
            _ => null,
        };
    internal ZipCompressionMethod HeaderMethod =>
        AesKeySize.HasValue ? ZipCompressionMethod.WinzipAes : compression;
    internal int AesExtraLength => AesKeySize.HasValue ? 11 : 0;

    internal byte[] EncodeFilename() => archiveEncoding.Encode(fileName);

    internal void ValidateComment() =>
        ValidateLength(
            archiveEncoding.GetEncoding().GetByteCount(Comment ?? string.Empty),
            "comment"
        );

    // The headers store these lengths in 16 bits. A longer value would corrupt the archive.
    internal static void ValidateLength(int length, string field)
    {
        if (length > ushort.MaxValue)
        {
            throw new ArgumentException(
                $"The ZIP {field} takes {length} bytes, but the format allows at most {ushort.MaxValue}."
            );
        }
    }

    // Both headers must advertise the same encryption, encoding and descriptor flags.
    internal HeaderFlags Flags
    {
        get
        {
            var flags =
                archiveEncoding.GetEncoding().CodePage == Encoding.UTF8.CodePage
                    ? HeaderFlags.Efs
                    : HeaderFlags.None;
            if (EncryptionType != ZipEncryptionType.None)
            {
                flags |= HeaderFlags.Encrypted;
            }
            if (UsesDataDescriptor)
            {
                flags |= HeaderFlags.UsePostDataDescriptor;
                if (compression == ZipCompressionMethod.LZMA)
                {
                    flags |= HeaderFlags.Bit1; // EOS marker
                }
            }
            return flags;
        }
    }

    // APPNOTE 4.4.3.2. Extractors such as Info-ZIP unzip skip entries that ask for a
    // newer version than they support, so each feature has to declare its own minimum.
    internal byte VersionNeeded =>
        compression switch
        {
            ZipCompressionMethod.LZMA
            or ZipCompressionMethod.PPMd
            or ZipCompressionMethod.ZStandard => 63,
            _ when AesKeySize.HasValue => 51,
            ZipCompressionMethod.BZip2 => 46,
            _ when UsesZip64 || HeaderOffset >= uint.MaxValue => 45,
            _ => 20,
        };

    internal void WriteAesExtra(Stream stream)
    {
        if (AesKeySize is not { } keySize)
        {
            return;
        }

        Span<byte> extra = stackalloc byte[11];
        BinaryPrimitives.WriteUInt16LittleEndian(extra, (ushort)ExtraDataType.WinZipAes);
        BinaryPrimitives.WriteUInt16LittleEndian(extra.Slice(2), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(extra.Slice(4), 2); // AE-2
        extra[6] = (byte)'A';
        extra[7] = (byte)'E';
        extra[8] = (byte)keySize;
        BinaryPrimitives.WriteUInt16LittleEndian(extra.Slice(9), (ushort)compression);
        stream.Write(extra);
    }

    internal void FillZip64Patch(Span<byte> patch)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(patch, 0x0001);
        BinaryPrimitives.WriteUInt16LittleEndian(patch.Slice(2), 16);
        BinaryPrimitives.WriteUInt64LittleEndian(patch.Slice(4), Decompressed);
        BinaryPrimitives.WriteUInt64LittleEndian(patch.Slice(12), Compressed);
    }

    internal int FillDataDescriptor(Span<byte> descriptor)
    {
        if (!UsesZip64 && (Compressed >= uint.MaxValue || Decompressed >= uint.MaxValue))
        {
            throw new NotSupportedException(
                "Attempted to write a stream that is larger than 4GiB without setting the zip64 option"
            );
        }

        // APPNOTE 4.3.9.2: ZIP64 descriptors use 8-byte sizes even for small entries.
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor, ZipHeaderFactory.POST_DATA_DESCRIPTOR);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.Slice(4), Crc);
        if (UsesZip64)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(descriptor.Slice(8), Compressed);
            BinaryPrimitives.WriteUInt64LittleEndian(descriptor.Slice(16), Decompressed);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor.Slice(8), (uint)Compressed);
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor.Slice(12), (uint)Decompressed);
        }
        return UsesZip64 ? 24 : 16;
    }

    internal uint Write(Stream outputStream)
    {
        var encodedFilename = EncodeFilename();
        var encodedComment = archiveEncoding.Encode(Comment ?? string.Empty);

        var zip64_stream =
            (UsesZip64 && UsesDataDescriptor)
            || Compressed >= uint.MaxValue
            || Decompressed >= uint.MaxValue;
        var zip64 = zip64_stream || HeaderOffset >= uint.MaxValue;
        var usedCompression = HeaderMethod;

        var compressedvalue = zip64 ? uint.MaxValue : (uint)Compressed;
        var decompressedvalue = zip64 ? uint.MaxValue : (uint)Decompressed;
        var headeroffsetvalue = zip64 ? uint.MaxValue : (uint)HeaderOffset;
        // The disk number stays zero, so it must not appear in the ZIP64 extra field.
        var zip64Length = zip64 ? (2 + 2 + 8 + 8 + 8) : 0;
        var extralength = zip64Length + AesExtraLength;
        var version = VersionNeeded;

        // Support for zero byte files
        if (Decompressed == 0 && Compressed == 0)
        {
            usedCompression = ZipCompressionMethod.None;
        }

        Span<byte> intBuf = stackalloc byte[] { 80, 75, 1, 2, version, HostSystem, version, 0 };
        //constant sig, then version made by, then version to extract
        outputStream.Write(intBuf);

        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)Flags);
        outputStream.Write(intBuf.Slice(0, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)usedCompression);
        outputStream.Write(intBuf.Slice(0, 2)); // zipping method
        BinaryPrimitives.WriteUInt32LittleEndian(intBuf, ModificationTime.DateTimeToDosTime());
        outputStream.Write(intBuf.Slice(0, 4));

        // zipping date and time
        BinaryPrimitives.WriteUInt32LittleEndian(intBuf, Crc);
        outputStream.Write(intBuf.Slice(0, 4)); // file CRC
        BinaryPrimitives.WriteUInt32LittleEndian(intBuf, compressedvalue);
        outputStream.Write(intBuf.Slice(0, 4)); // compressed file size
        BinaryPrimitives.WriteUInt32LittleEndian(intBuf, decompressedvalue);
        outputStream.Write(intBuf.Slice(0, 4)); // uncompressed file size
        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)encodedFilename.Length);
        outputStream.Write(intBuf.Slice(0, 2)); // Filename in zip
        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)extralength);
        outputStream.Write(intBuf.Slice(0, 2)); // extra length
        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)encodedComment.Length);
        outputStream.Write(intBuf.Slice(0, 2));

        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, 0);
        outputStream.Write(intBuf.Slice(0, 2)); // disk=0

        // Internal file attributes:
        // Bit 0: apparent ASCII/ text file
        // Bit 1: reserved
        // Bit 2: control field records precede logical records
        // Bits 3 - 16: unused
        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, 0);
        outputStream.Write(intBuf.Slice(0, 2)); // file type: binary, Internal file attributes

        // External flags are host-dependent, this might match DOS
        // Bit 0: Read-Only
        // Bit 1: Hidden
        // Bit 2: System
        // Bit 3: Label
        // Bit 4: Directory
        // Bit 5: Archive
        // The upper half holds the Unix mode when the host system is Unix.
        BinaryPrimitives.WriteUInt32LittleEndian(intBuf, ExternalAttributes);
        outputStream.Write(intBuf.Slice(0, 4)); // External file attributes

        BinaryPrimitives.WriteUInt32LittleEndian(intBuf, headeroffsetvalue);
        outputStream.Write(intBuf.Slice(0, 4)); // Offset of header

        outputStream.Write(encodedFilename, 0, encodedFilename.Length);
        if (zip64)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(intBuf, 0x0001);
            outputStream.Write(intBuf.Slice(0, 2));
            BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)(zip64Length - 4));
            outputStream.Write(intBuf.Slice(0, 2));

            BinaryPrimitives.WriteUInt64LittleEndian(intBuf, Decompressed);
            outputStream.Write(intBuf);
            BinaryPrimitives.WriteUInt64LittleEndian(intBuf, Compressed);
            outputStream.Write(intBuf);
            BinaryPrimitives.WriteUInt64LittleEndian(intBuf, HeaderOffset);
            outputStream.Write(intBuf);
        }

        WriteAesExtra(outputStream);
        outputStream.Write(encodedComment, 0, encodedComment.Length);

        return (uint)(
            8
            + 2
            + 2
            + 4
            + 4
            + 4
            + 4
            + 2
            + 2
            + 2
            + 2
            + 2
            + 2
            + 2
            + 4
            + encodedFilename.Length
            + extralength
            + encodedComment.Length
        );
    }
}
