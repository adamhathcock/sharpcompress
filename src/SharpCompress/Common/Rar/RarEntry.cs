using System;
using SharpCompress.Common.Options;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.Services;

namespace SharpCompress.Common.Rar;

public abstract class RarEntry : Entry
{
    private readonly TimeProvider _clock = LibraryDefaults.Time;

    internal abstract FileHeader FileHeader { get; }

    protected RarEntry(IReaderOptions readerOptions)
        : base(readerOptions) { }

    /// <summary>
    /// As the V2017 port isn't complete, add this check to use the legacy Rar code.
    /// </summary>
    internal bool IsRarV3 =>
        FileHeader.CompressionAlgorithm == 15
        || FileHeader.CompressionAlgorithm == 20
        || FileHeader.CompressionAlgorithm == 26
        || FileHeader.CompressionAlgorithm == 29
        || FileHeader.CompressionAlgorithm == 36; //Nanook - Added 20+26 as Test arc from WinRar2.8 (algo 20) was failing with 2017 code

    /// <summary>
    /// The File's 32 bit CRC Hash, or 0 if the header has none. RAR 7 omits it for directories.
    /// </summary>
    public override long Crc => ToCrc(FileHeader.FileCrc);

    private protected static long ToCrc(byte[]? hash) =>
        hash is null ? 0 : BitConverter.ToUInt32(hash, 0);

    /// <summary>
    /// The path of the file internal to the Rar Archive.
    /// </summary>
    public override string? Key => FileHeader.FileName;

    public override string? LinkTarget => null;

    /// <summary>
    /// The entry last modified time in the archive, if recorded
    /// </summary>
    public override DateTime? LastModifiedTime =>
        _clock.ToLocalTime(FileHeader.FileLastModifiedTime);

    /// <summary>
    /// The entry create time in the archive, if recorded
    /// </summary>
    public override DateTime? CreatedTime => _clock.ToLocalTime(FileHeader.FileCreatedTime);

    /// <summary>
    /// The entry last accessed time in the archive, if recorded
    /// </summary>
    public override DateTime? LastAccessedTime =>
        _clock.ToLocalTime(FileHeader.FileLastAccessedTime);

    /// <summary>
    /// The time when the entry was archived, if recorded
    /// </summary>
    public override DateTime? ArchivedTime => _clock.ToLocalTime(FileHeader.FileArchivedTime);

    /// <summary>
    /// Entry is password protected and encrypted and cannot be extracted.
    /// </summary>
    public override bool IsEncrypted => FileHeader.IsEncrypted;

    /// <summary>
    /// Throws when the entry's data cannot be decrypted, instead of returning the encrypted bytes.
    /// </summary>
    internal void ThrowIfCannotDecrypt()
    {
        if (!FileHeader.IsEncrypted)
        {
            return;
        }

        if (Options.Password is null)
        {
            throw new CryptographicException("Encrypted Rar entry has no password specified.");
        }

        // Only AES (RAR 3.x and later, with a salt) is implemented. RAR 1.5 - 2.x entries use
        // older ciphers and have no salt.
        if (!FileHeader.IsRar5 && FileHeader.R4Salt is null)
        {
            throw new CryptographicException(
                "The encryption of this Rar entry (RAR 1.5 - 2.x) is not supported."
            );
        }
    }

    /// <summary>
    /// Entry Windows file attributes
    /// </summary>
    public override int? Attrib => (int)FileHeader.FileAttributes;

    internal override int? WindowsAttributes => FileHeader.IsUnixHost ? null : Attrib;

    /// <summary>
    /// Entry is a directory
    /// </summary>
    public override bool IsDirectory => FileHeader.IsDirectory;

    public override bool IsSplitAfter => FileHeader.IsSplitAfter;

    public bool IsRedir => FileHeader.IsRedir;

    public string? RedirTargetName => FileHeader.RedirTargetName;

    public override string ToString() =>
        string.Format(
            Constants.DefaultCultureInfo,
            "Entry Path: {0} Compressed Size: {1} Uncompressed Size: {2} CRC: {3}",
            Key,
            CompressedSize,
            Size,
            Crc
        );
}
