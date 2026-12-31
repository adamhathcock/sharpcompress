using System;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Common.Zip;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Providers;
using SharpCompress.Writers;
using D = SharpCompress.Compressors.Deflate;

namespace SharpCompress.Writers.Zip;

/// <summary>
/// Options for configuring Zip writer behavior.
/// </summary>
/// <remarks>
/// Configure zip writing with constructors, property setters, or the <c>with</c> expression:
/// <code>
/// var options = new ZipWriterOptions(CompressionType.Deflate);
/// options = options with { UseZip64 = true };
/// </code>
/// </remarks>
public sealed record ZipWriterOptions : IWriterOptions
{
    /// <summary>File settings for path and FileInfo operations. Ignored for supplied streams.</summary>
    public FileOpenOptions FileOpenOptions { get; set; } = FileOpenOptions.ForWriting;

    private CompressionType _compressionType;
    private int _compressionLevel;

    /// <summary>
    /// The compression type to use for the archive.
    /// </summary>
    public CompressionType CompressionType
    {
        get => _compressionType;
        set => _compressionType = value;
    }

    /// <summary>
    /// The compression level to be used when the compression type supports variable levels.
    /// </summary>
    public int CompressionLevel
    {
        get => _compressionLevel;
        set
        {
            CompressionLevelValidation.Validate(CompressionType, value);
            _compressionLevel = value;
        }
    }

    /// <summary>
    /// SharpCompress will keep the supplied streams open.  Default is true.
    /// </summary>
    public bool LeaveStreamOpen { get; set; } = true;

    /// <summary>
    /// Encoding to use for archive entry names.
    /// </summary>
    public IArchiveEncoding ArchiveEncoding { get; set; } = new ArchiveEncoding();

    /// <summary>
    /// An optional progress reporter for tracking compression operations.
    /// </summary>
    public IProgress<ProgressReport>? Progress { get; set; }

    /// <summary>
    /// Buffer size for writer stream copy operations.
    /// </summary>
    public int BufferSize { get; set; } = Constants.BufferSize;

    /// <summary>
    /// Registry of compression providers.
    /// Defaults to <see cref="CompressionProviderRegistry.Default" /> but can be replaced with custom implementations.
    /// </summary>
    public CompressionProviderRegistry Providers { get; set; } =
        CompressionProviderRegistry.Default;

    /// <summary>
    /// When true, opts in to a format's optional parallel encode. No writer currently implements
    /// parallel encoding; reserved for future use. Default is false.
    /// </summary>
    public bool EnableParallelism { get; set; }

    /// <summary>
    /// Optional comment for the archive.
    /// </summary>
    public string? ArchiveComment { get; set; }

    /// <summary>
    /// Encrypt file contents with this password. Null leaves entries unencrypted;
    /// empty passwords are rejected. Names and other metadata remain visible.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Encryption method. Supplying only a password selects WinZip AES-256.
    /// Explicit encryption methods require a password.
    /// </summary>
    public ZipEncryptionType EncryptionType { get; set; }

    // The record's generated ToString would include the plaintext password.
    public override string ToString() =>
        $"ZipWriterOptions {{ CompressionType = {CompressionType}, CompressionLevel = {CompressionLevel}, UseZip64 = {UseZip64}, EncryptionType = {EncryptionType} }}";

    /// <summary>
    /// Sets a value indicating if zip64 support is enabled.
    /// If this is not set, individual compressed and uncompressed sizes must be
    /// less than 0xFFFFFFFF bytes (the ZIP64 size sentinel).
    /// Non-seekable output streams use 64-bit data descriptors when enabled.
    /// Archives larger than 4GiB are supported without this option as long as
    /// every entry's sizes remain below that limit.
    /// </summary>
    public bool UseZip64 { get; set; }

    /// <summary>
    /// Creates a new ZipWriterOptions instance with the specified compression type.
    /// </summary>
    /// <param name="compressionType">The compression type for the archive.</param>
    public ZipWriterOptions(CompressionType compressionType)
    {
        CompressionType = compressionType;
        CompressionLevel = compressionType switch
        {
            CompressionType.ZStandard => 3,
            CompressionType.Deflate => (int)D.CompressionLevel.Default,
            CompressionType.Deflate64 => (int)D.CompressionLevel.Default,
            CompressionType.GZip => (int)D.CompressionLevel.Default,
            _ => 0,
        };
    }

    /// <summary>
    /// Creates a new ZipWriterOptions instance with the specified compression type and level.
    /// </summary>
    /// <param name="compressionType">The compression type for the archive.</param>
    /// <param name="compressionLevel">The compression level (algorithm-specific).</param>
    public ZipWriterOptions(CompressionType compressionType, int compressionLevel)
    {
        CompressionType = compressionType;
        CompressionLevel = compressionLevel;
    }

    /// <summary>
    /// Creates a new ZipWriterOptions instance with the specified compression type and Deflate compression level.
    /// </summary>
    /// <param name="compressionType">The compression type for the archive.</param>
    /// <param name="compressionLevel">The Deflate compression level.</param>
    public ZipWriterOptions(CompressionType compressionType, D.CompressionLevel compressionLevel)
        : this(compressionType, (int)compressionLevel) { }

    /// <summary>
    /// Creates a new ZipWriterOptions instance from an existing WriterOptions instance.
    /// </summary>
    /// <param name="options">The WriterOptions to copy values from.</param>
    public ZipWriterOptions(WriterOptions options)
        : this(options.CompressionType, options.CompressionLevel)
    {
        FileOpenOptions = options.FileOpenOptions;
        LeaveStreamOpen = options.LeaveStreamOpen;
        ArchiveEncoding = options.ArchiveEncoding;
        Progress = options.Progress;
        BufferSize = options.BufferSize;
        Providers = options.Providers;
    }

    /// <summary>
    /// Creates a new ZipWriterOptions instance from an existing IWriterOptions instance.
    /// </summary>
    /// <param name="options">The IWriterOptions to copy values from.</param>
    public ZipWriterOptions(IWriterOptions options)
        : this(options.CompressionType, options.CompressionLevel)
    {
        FileOpenOptions = options.GetFileOpenOptions();
        LeaveStreamOpen = options.LeaveStreamOpen;
        ArchiveEncoding = options.ArchiveEncoding;
        Progress = options.Progress;
        BufferSize = options.BufferSize;
        Providers = options.Providers;
        if (options is ZipWriterOptions zip)
        {
            UseZip64 = zip.UseZip64;
            ArchiveComment = zip.ArchiveComment;
            Password = zip.Password;
            EncryptionType = zip.EncryptionType;
        }
    }

    /// <summary>
    /// Implicit conversion from CompressionType to ZipWriterOptions.
    /// </summary>
    /// <param name="compressionType">The compression type.</param>
    public static implicit operator ZipWriterOptions(CompressionType compressionType) =>
        new(compressionType);
}
