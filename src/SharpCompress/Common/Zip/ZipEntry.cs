using System;
using System.Collections.Generic;
using System.Linq;
using SharpCompress.Common.Options;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.Services;

namespace SharpCompress.Common.Zip;

public class ZipEntry : Entry
{
    private readonly ZipFilePart? _filePart;

    // WinZip AES extra data constants
    private const int MinimumWinZipAesExtraDataLength = 7;
    private const int WinZipAesCompressionMethodOffset = 5;

    internal ZipEntry(ZipFilePart? filePart, IReaderOptions readerOptions)
        : base(readerOptions)
    {
        if (filePart == null)
        {
            return;
        }
        _filePart = filePart;

        // Prefer the higher precision NTFS field independently for each timestamp.
        var extra = filePart.Header.Extra;
        NtfsExtraField? ntfs = null;
        UnixTimeExtraField? unixField = null;
        for (var i = 0; i < extra.Count; i++)
        {
            switch (extra[i])
            {
                case NtfsExtraField field:
                    ntfs ??= field;
                    break;
                case UnixTimeExtraField field:
                    unixField ??= field;
                    break;
            }
        }
        var unix = unixField?.UnicodeTimes;
        var clock = LibraryDefaults.Time;
        LastAccessedTime = clock.ToLocalTime(ntfs?.AccessedUtc ?? unix?.Accessed);
        CreatedTime = clock.ToLocalTime(ntfs?.CreatedUtc ?? unix?.Created);
        LastModifiedTime = clock.ToLocalTime(ntfs?.ModifiedUtc ?? unix?.Modified);
        if (LastModifiedTime is null)
        {
            var dosTime = Utility.DosDateToDateTime(
                filePart.Header.OriginalLastModifiedDate,
                filePart.Header.OriginalLastModifiedTime,
                useFallback: false
            );
            LastModifiedTime = dosTime == DateTime.MinValue ? null : dosTime;
        }
    }

    public override CompressionType CompressionType
    {
        get
        {
            var compressionMethod = GetActualCompressionMethod();
            return compressionMethod switch
            {
                ZipCompressionMethod.BZip2 => CompressionType.BZip2,
                ZipCompressionMethod.Deflate => CompressionType.Deflate,
                ZipCompressionMethod.Deflate64 => CompressionType.Deflate64,
                ZipCompressionMethod.LZMA => CompressionType.LZMA,
                ZipCompressionMethod.PPMd => CompressionType.PPMd,
                ZipCompressionMethod.None => CompressionType.None,
                ZipCompressionMethod.Shrink => CompressionType.Shrink,
                ZipCompressionMethod.Reduce1 => CompressionType.Reduce1,
                ZipCompressionMethod.Reduce2 => CompressionType.Reduce2,
                ZipCompressionMethod.Reduce3 => CompressionType.Reduce3,
                ZipCompressionMethod.Reduce4 => CompressionType.Reduce4,
                ZipCompressionMethod.Explode => CompressionType.Explode,
                ZipCompressionMethod.ZStandard => CompressionType.ZStandard,
                ZipCompressionMethod.Xz => CompressionType.Xz,
                _ => CompressionType.Unknown,
            };
        }
    }

    private ZipCompressionMethod GetActualCompressionMethod()
    {
        if (_filePart?.Header.CompressionMethod != ZipCompressionMethod.WinzipAes)
        {
            return _filePart?.Header.CompressionMethod ?? ZipCompressionMethod.None;
        }

        // For WinZip AES, the actual compression method is stored in the extra data
        var aesExtraData = _filePart.Header.Extra.FirstOrDefault(x =>
            x.Type == ExtraDataType.WinZipAes
        );

        if (aesExtraData is null || aesExtraData.DataBytes.Length < MinimumWinZipAesExtraDataLength)
        {
            return ZipCompressionMethod.WinzipAes;
        }

        // The compression method is at offset 5 in the extra data
        return (ZipCompressionMethod)
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(
                aesExtraData.DataBytes.AsSpan(WinZipAesCompressionMethodOffset)
            );
    }

    public override long Crc => _filePart?.Header.Crc ?? 0;

    internal override ChecksumDescriptor Checksum
    {
        get
        {
            if (
                _filePart is null
                || IsDirectory
                || !_filePart.Header.IsCrcAvailable
                || !IsReliableCrcMetadata(_filePart.Header)
            )
            {
                return default;
            }

            return new ChecksumDescriptor(
                ChecksumKind.Crc32,
                _filePart.Header.Crc,
                IsAvailable: true
            );
        }
    }

    private static bool IsReliableCrcMetadata(ZipFileEntry header)
    {
        if (header.CompressionMethod != ZipCompressionMethod.WinzipAes)
        {
            return true;
        }

        var aesExtraData = header.Extra.FirstOrDefault(x => x.Type == ExtraDataType.WinZipAes);
        if (aesExtraData is null || aesExtraData.DataBytes.Length < MinimumWinZipAesExtraDataLength)
        {
            return false;
        }

        var vendorVersion = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(
            aesExtraData.DataBytes
        );

        // WinZip AES AE-2 stores a zero CRC field by design and relies on AES authentication.
        return vendorVersion == 0x0001;
    }

    public override string? Key => _filePart?.Header.Name;

    public override string? LinkTarget => null;

    public override long CompressedSize => _filePart?.Header.CompressedSize ?? 0;

    public override long Size => _filePart?.Header.UncompressedSize ?? 0;

    public override DateTime? LastModifiedTime { get; }

    public override DateTime? CreatedTime { get; }

    public override DateTime? LastAccessedTime { get; }

    public override DateTime? ArchivedTime => null;

    public override bool IsEncrypted => _filePart?.Header.IsEncrypted ?? false;

    public override bool IsDirectory => _filePart?.Header.IsDirectory ?? false;

    public override bool IsSplitAfter => false;

    internal override IEnumerable<FilePart> Parts => _filePart.Empty();

    internal override bool HasData => _filePart?.Header.HasData ?? false;

    public override int? Attrib => (int?)_filePart?.Header.ExternalFileAttributes;

    // The high 16 bits hold the Unix mode.
    internal override int? WindowsAttributes => Attrib & 0x7FFF;

    internal DirectoryEntryHeader? DirectoryEntryHeader =>
        (_filePart as SeekableZipFilePart)?.DirectoryEntryHeader;

    public string? Comment => _filePart?.Header.Comment;
}
