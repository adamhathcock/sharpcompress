using System;
using SharpCompress.Common.Options;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.Compressors.Rar;
using SharpCompress.Readers;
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
    /// The file's CRC32, or null if absent.
    /// </summary>
    public override uint? Crc => FileHeader.StoredCrc;

    internal RarStream CreateDecoder(IRarUnpack unpack, MultiVolumeReadOnlyStreamBase input)
    {
        if (Options is ReaderOptions { CheckCrc: false })
        {
            return new RarStream(unpack, FileHeader, input);
        }
        return !IsRarV3 && FileHeader.FileCrc?.Length > 5
            ? new RarBLAKE2spStream(unpack, FileHeader, input)
            : new RarCrcStream(unpack, FileHeader, input);
    }

    /// <summary>
    /// The path of the file internal to the Rar Archive.
    /// </summary>
    public override string? Key => FileHeader.FileName;

    /// <summary>
    /// The target of a RAR5 symbolic link or junction. Null for hard links and references to an
    /// identical file, see <see cref="RedirTargetName"/>.
    /// </summary>
    public override string? LinkTarget =>
        FileHeader.IsSymbolicLink ? FileHeader.RedirTargetName : null;

    // Links and references to other entries have a header only.
    internal override bool HasData => !IsDirectory && !IsRedir;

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
    /// Entry is a directory. False for symbolic links to a directory, as in TAR.
    /// </summary>
    public override bool IsDirectory => FileHeader.IsDirectory && !FileHeader.IsSymbolicLink;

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
            Crc?.ToString(Constants.DefaultCultureInfo) ?? "unavailable"
        );
}
