using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Compressors.PPMd;
using SharpCompress.IO;
using SharpCompress.Services;

namespace SharpCompress.Writers.Zip;

public partial class ZipWriter : AbstractWriter
{
    private readonly CompressionType compressionType;
    private readonly int compressionLevel;
    private readonly List<ZipCentralDirectoryEntry> entries = new();
    private string zipComment;
    private long streamPosition;
    private byte[]? patchBuffer;
    private PpmdProperties? ppmdProps;
    private readonly bool isZip64;
    private readonly string? password;
    private readonly ZipEncryptionType encryptionType;

    public ZipWriter(Stream destination, ZipWriterOptions zipWriterOptions)
        : base(ArchiveType.Zip, zipWriterOptions)
    {
        SetArchiveComment(zipWriterOptions.ArchiveComment);
        isZip64 = zipWriterOptions.UseZip64;
        if (destination.CanSeek)
        {
            streamPosition = destination.Position;
        }

        compressionType = zipWriterOptions.CompressionType;
        compressionLevel = zipWriterOptions.CompressionLevel;
        password = zipWriterOptions.Password;
        if (password is { Length: 0 })
        {
            throw new ArgumentException("ZIP passwords cannot be empty.", nameof(zipWriterOptions));
        }
        encryptionType = zipWriterOptions.EncryptionType switch
        {
            ZipEncryptionType.None => password is null
                ? ZipEncryptionType.None
                : ZipEncryptionType.Aes256,
            ZipEncryptionType.Aes128
            or ZipEncryptionType.Aes256
            or ZipEncryptionType.PkwareTraditional => password is not null
                ? zipWriterOptions.EncryptionType
                : throw new ArgumentException(
                    "ZIP encryption requires a password.",
                    nameof(zipWriterOptions)
                ),
            _ => throw new ArgumentOutOfRangeException(
                nameof(zipWriterOptions),
                "Unknown ZIP encryption method."
            ),
        };

        if (WriterOptions.LeaveStreamOpen)
        {
            destination = SharpCompressStream.CreateNonDisposing(destination);
        }
        InitializeStream(destination);
    }

    // The comment of an existing archive is only known once all its entries have been read.
    [MemberNotNull(nameof(zipComment))]
    internal void SetArchiveComment(string? comment)
    {
        comment ??= string.Empty;
        ZipCentralDirectoryEntry.ValidateLength(
            WriterOptions.ArchiveEncoding.GetEncoding().GetByteCount(comment),
            "archive comment"
        );
        // Dispose writes the end record even when SaveTo rejects a re-encoded comment.
        zipComment = comment;
    }

    private PpmdProperties PpmdProperties => ppmdProps ??= new PpmdProperties();

    private void ReleaseHeaderBuffer()
    {
        headerBuffer?.Dispose();
        headerBuffer = null;
    }

    protected override void Dispose(bool isDisposing)
    {
        if (isDisposing && !_isDisposed)
        {
            ReleaseHeaderBuffer();
            ulong size = 0;
            foreach (var entry in entries)
            {
                size += entry.Write(OutputStream.NotNull());
            }
            WriteEndRecord(size);
        }
        base.Dispose(isDisposing);
    }

    private ZipCompressionMethod ToZipCompressionMethod(CompressionType compressionType) =>
        compressionType switch
        {
            CompressionType.None => ZipCompressionMethod.None,
            CompressionType.Deflate => ZipCompressionMethod.Deflate,
            CompressionType.BZip2 => ZipCompressionMethod.BZip2,
            CompressionType.LZMA when encryptionType != ZipEncryptionType.None =>
                throw new NotSupportedException("Encrypted ZIP entries do not support LZMA."),
            CompressionType.LZMA => ZipCompressionMethod.LZMA,
            CompressionType.PPMd => ZipCompressionMethod.PPMd,
            CompressionType.ZStandard => ZipCompressionMethod.ZStandard,
            _ => throw new InvalidFormatException("Invalid compression method: " + compressionType),
        };

    public Stream WriteToStream(string entryPath, ZipWriterEntryOptions options)
    {
        options.ValidateWithFallback(compressionType, compressionLevel);
        var compression = ToZipCompressionMethod(options.CompressionType ?? compressionType);

        entryPath = NormalizeFilename(entryPath);
        options.ModificationDateTime ??= LibraryDefaults.Time.GetLocalDateTime();
        options.EntryComment ??= string.Empty;
        var entry = new ZipCentralDirectoryEntry(
            compression,
            entryPath,
            (ulong)streamPosition,
            WriterOptions.ArchiveEncoding
        )
        {
            Comment = options.EntryComment,
            HostSystem = options.HostSystem,
            ExternalAttributes = options.ExternalAttributes
                ?? ZipCentralDirectoryEntry.DefaultExternalAttributes,
            ModificationTime = options.ModificationDateTime,
            EncryptionType = encryptionType,
        };

        // Use the archive default setting for zip64 and allow overrides
        var useZip64 = isZip64;
        if (options.EnableZip64.HasValue)
        {
            useZip64 = options.EnableZip64.Value;
        }

        var headersize = (uint)WriteHeader(
            entry,
            useZip64,
            usesDataDescriptor: !OutputStream.NotNull().CanSeek
        );
        streamPosition += headersize;
        return new ZipWritingStream(
            this,
            OutputStream.NotNull(),
            entry,
            compression,
            options.CompressionLevel ?? compressionLevel
        );
    }

    private string NormalizeFilename(string filename) =>
        Utility.NormalizeTarOrZipEntryName(filename);

    private string NormalizeDirectoryName(string directoryName)
    {
        directoryName = NormalizeFilename(directoryName);
        // Ensure directory name ends with '/' for zip format
        if (!string.IsNullOrEmpty(directoryName) && !directoryName.EndsWith('/'))
        {
            directoryName += '/';
        }
        return directoryName;
    }

    private int WriteHeader(ZipCentralDirectoryEntry entry, bool useZip64, bool usesDataDescriptor)
    {
        var outputStream = OutputStream.NotNull();
        return WriteHeader(outputStream, entry, useZip64, usesDataDescriptor);
    }

    private int WriteHeader(
        Stream stream,
        ZipCentralDirectoryEntry entry,
        bool useZip64,
        bool usesDataDescriptor
    )
    {
        // ZipCrypto needs a check byte before the CRC is known. Bit 3 selects the
        // DOS time check byte and requires a descriptor even for seekable output.
        entry.UsesDataDescriptor =
            usesDataDescriptor || entry.EncryptionType == ZipEncryptionType.PkwareTraditional;
        entry.UsesZip64 = useZip64;

        var encodedFilename = entry.EncodeFilename();
        ZipCentralDirectoryEntry.ValidateLength(encodedFilename.Length, "entry name");
        entry.ValidateComment();

        Span<byte> intBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(intBuf, ZipHeaderFactory.ENTRY_HEADER_BYTES);
        stream.Write(intBuf);
        stream.Write(stackalloc byte[] { entry.VersionNeeded, 0 });
        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)entry.Flags);
        stream.Write(intBuf.Slice(0, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)entry.HeaderMethod);
        stream.Write(intBuf.Slice(0, 2)); // zipping method
        BinaryPrimitives.WriteUInt32LittleEndian(
            intBuf,
            entry.ModificationTime.DateTimeToDosTime()
        );
        stream.Write(intBuf);

        // Use the destination's seekability, not the async header buffer's.
        var patchSizes = OutputStream.NotNull().CanSeek && !entry.UsesDataDescriptor;
        // Directories are never patched, so their header needs the ZIP64 placeholders too.
        var sizePlaceholder = useZip64 ? uint.MaxValue : 0;
        WriteFooter(stream, 0, sizePlaceholder, sizePlaceholder);

        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)encodedFilename.Length);
        stream.Write(intBuf.Slice(0, 2)); // filename length

        var zip64Length = useZip64 ? 2 + 2 + 8 + 8 : 0;
        var extralength = zip64Length + entry.AesExtraLength;

        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)extralength);
        stream.Write(intBuf.Slice(0, 2)); // extra length
        stream.Write(encodedFilename, 0, encodedFilename.Length);

        if (useZip64)
        {
            Span<byte> extra = stackalloc byte[zip64Length];
            extra.Clear();
            BinaryPrimitives.WriteUInt16LittleEndian(extra, 0x0001);
            BinaryPrimitives.WriteUInt16LittleEndian(extra.Slice(2), 16);
            if (patchSizes)
            {
                // Seekable entries fill the reserved extra field when their data is complete.
                entry.Zip64HeaderOffset = (uint)(
                    6 + 2 + 2 + 4 + 12 + 2 + 2 + encodedFilename.Length
                );
            }
            stream.Write(extra);
        }
        entry.WriteAesExtra(stream);

        return 6 + 2 + 2 + 4 + 12 + 2 + 2 + encodedFilename.Length + extralength;
    }

    private void WriteFooter(uint crc, uint compressed, uint uncompressed) =>
        WriteFooter(OutputStream.NotNull(), crc, compressed, uncompressed);

    private static void WriteFooter(Stream stream, uint crc, uint compressed, uint uncompressed)
    {
        Span<byte> footer = stackalloc byte[12];
        FillFooter(footer, crc, compressed, uncompressed);
        stream.Write(footer);
    }

    private static void FillFooter(Span<byte> footer, uint crc, uint compressed, uint uncompressed)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(footer, crc);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.Slice(4), compressed);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.Slice(8), uncompressed);
    }

    private void WriteEndRecord(ulong size) => WriteEndRecord(OutputStream.NotNull(), size);

    private void WriteEndRecord(Stream stream, ulong size)
    {
        // 0xFFFF in the end record means the count is in the ZIP64 record.
        var zip64EndOfCentralDirectoryNeeded =
            entries.Count >= ushort.MaxValue
            || streamPosition >= uint.MaxValue
            || size >= uint.MaxValue;

        var sizevalue = size >= uint.MaxValue ? uint.MaxValue : (uint)size;
        var streampositionvalue =
            streamPosition >= uint.MaxValue ? uint.MaxValue : (uint)streamPosition;

        Span<byte> intBuf = stackalloc byte[8];
        if (zip64EndOfCentralDirectoryNeeded)
        {
            var recordlen = 2 + 2 + 4 + 4 + 8 + 8 + 8 + 8;

            // Write zip64 end of central directory record
            stream.Write(stackalloc byte[] { 80, 75, 6, 6 });

            BinaryPrimitives.WriteUInt64LittleEndian(intBuf, (ulong)recordlen);
            stream.Write(intBuf); // Size of zip64 end of central directory record
            BinaryPrimitives.WriteUInt16LittleEndian(intBuf, 45);
            stream.Write(intBuf.Slice(0, 2)); // Made by
            BinaryPrimitives.WriteUInt16LittleEndian(intBuf, 45);
            stream.Write(intBuf.Slice(0, 2)); // Version needed

            BinaryPrimitives.WriteUInt32LittleEndian(intBuf, 0);
            stream.Write(intBuf.Slice(0, 4)); // Disk number
            stream.Write(intBuf.Slice(0, 4)); // Central dir disk

            // TODO: entries.Count is int, so max 2^31 files
            BinaryPrimitives.WriteUInt64LittleEndian(intBuf, (ulong)entries.Count);
            stream.Write(intBuf); // Entries in this disk
            stream.Write(intBuf); // Total entries
            BinaryPrimitives.WriteUInt64LittleEndian(intBuf, size);
            stream.Write(intBuf); // Central Directory size
            BinaryPrimitives.WriteUInt64LittleEndian(intBuf, (ulong)streamPosition);
            stream.Write(intBuf); // Disk offset

            // Write zip64 end of central directory locator
            stream.Write(stackalloc byte[] { 80, 75, 6, 7 });

            BinaryPrimitives.WriteUInt32LittleEndian(intBuf, 0);
            stream.Write(intBuf.Slice(0, 4)); // Entry disk
            BinaryPrimitives.WriteUInt64LittleEndian(intBuf, (ulong)streamPosition + size);
            stream.Write(intBuf); // Offset to the zip64 central directory
            BinaryPrimitives.WriteUInt32LittleEndian(intBuf, 1);
            stream.Write(intBuf.Slice(0, 4)); // Number of disks

            streamPosition += 4 + 8 + recordlen + (4 + 4 + 8 + 4);
        }

        // Write normal end of central directory record
        stream.Write(stackalloc byte[] { 80, 75, 5, 6, 0, 0, 0, 0 });
        BinaryPrimitives.WriteUInt16LittleEndian(
            intBuf,
            (ushort)(entries.Count < 0xFFFF ? entries.Count : 0xFFFF)
        );
        stream.Write(intBuf.Slice(0, 2));
        stream.Write(intBuf.Slice(0, 2));
        BinaryPrimitives.WriteUInt32LittleEndian(intBuf, sizevalue);
        stream.Write(intBuf.Slice(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(intBuf, streampositionvalue);
        stream.Write(intBuf.Slice(0, 4));
        var encodedComment = WriterOptions.ArchiveEncoding.Encode(zipComment);
        BinaryPrimitives.WriteUInt16LittleEndian(intBuf, (ushort)encodedComment.Length);
        stream.Write(intBuf.Slice(0, 2));
        stream.Write(encodedComment, 0, encodedComment.Length);
    }
}
