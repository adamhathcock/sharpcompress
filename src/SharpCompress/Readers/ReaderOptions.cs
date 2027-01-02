using System;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.Compressors;
using SharpCompress.Providers;

namespace SharpCompress.Readers;

/// <summary>
/// Options for configuring reader behavior when opening archives.
/// </summary>
/// <remarks>
/// Use preset properties, setters, and fluent helpers for common configurations:
/// <code>
/// var options = ReaderOptions.ForExternalStream
///     .WithPassword("secret")
///     .WithLookForHeader(true);
/// </code>
/// Or use object initializers for simple cases:
/// <code>
/// var options = new ReaderOptions { Password = "secret", LeaveStreamOpen = false };
/// </code>
/// </remarks>
public sealed record ReaderOptions : IReaderOptions
{
    /// <summary>File settings for path and FileInfo operations. Ignored for supplied streams.</summary>
    public FileOpenOptions FileOpenOptions { get; set; } = FileOpenOptions.ForReading;

    /// <summary>
    /// Whether SharpCompress leaves the supplied streams open when the reader/archive is disposed.
    /// As of v0.21, the library is documented to close streams by default; this option now defaults to false.
    /// Set to true when passing caller-owned streams that should not be disposed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Default behavior (LeaveStreamOpen = false):</b>
    /// When you open an archive from a file path (e.g., <c>GZipArchive.OpenArchive(filePath)</c>),
    /// SharpCompress manages the stream lifetime and closes it on Dispose.
    /// </para>
    /// <para>
    /// <b>Caller-provided streams (LeaveStreamOpen = true):</b>
    /// When you pass a stream you created (FileStream, MemoryStream, NetworkStream, etc.),
    /// set LeaveStreamOpen = true to prevent SharpCompress from disposing it.
    /// Use <see cref="ForExternalStream"/> preset for convenience.
    /// </para>
    /// <para>
    /// <b>Example:</b>
    /// <code>
    /// // File-based: stream managed by library
    /// using var archive = GZipArchive.OpenArchive(filePath); // LeaveStreamOpen = false
    ///
    /// // Caller-provided stream: caller manages lifetime
    /// using var stream = File.OpenRead(filePath);
    /// var options = new ReaderOptions { LeaveStreamOpen = true };
    /// using var archive = GZipArchive.OpenArchive(stream, options);
    /// </code>
    /// </para>
    /// </remarks>
    public bool LeaveStreamOpen { get; set; } = false;

    /// <summary>
    /// Encoding to use for archive entry names.
    /// </summary>
    public IArchiveEncoding ArchiveEncoding { get; set; } = new ArchiveEncoding();

    /// <summary>
    /// Search for embedded or self-extracting archives within 4 MiB for RAR and 8 MiB for 7z.
    /// Searching beyond the start of a 7z stream requires a seekable stream.
    /// The seekable ZIP archive reader handles leading data independently of this option.
    /// </summary>
    public bool LookForHeader { get; set; }

    internal const int DefaultMaxSevenZipEntries = 250_000;
    private int maxSevenZipEntries = DefaultMaxSevenZipEntries;

    /// <summary>
    /// Maximum number of entries in a 7z archive, including directories and empty files.
    /// Defaults to 250,000. Zero allows only empty archives.
    /// </summary>
    public int MaxSevenZipEntries
    {
        get => maxSevenZipEntries;
        set =>
            maxSevenZipEntries =
                value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    internal const long DefaultMaxSevenZipDecodedMetadataBytes = 256L << 20;
    private long maxSevenZipDecodedMetadataBytes = DefaultMaxSevenZipDecodedMetadataBytes;

    /// <summary>
    /// Maximum combined decoded size of the 7z encoded header and additional metadata
    /// streams, in bytes. Defaults to 256 MiB. Zero permits no decoded metadata bytes.
    /// </summary>
    public long MaxSevenZipDecodedMetadataBytes
    {
        get => maxSevenZipDecodedMetadataBytes;
        set =>
            maxSevenZipDecodedMetadataBytes =
                value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    private long maxSevenZipParallelFolderBytes = 256L << 20;

    /// <summary>
    /// Maximum decoded size in bytes of a 7z folder buffered in a temporary file
    /// when parallel decoding is enabled. Larger folders decode sequentially.
    /// Defaults to 256 MiB. Zero disables parallel folder decoding.
    /// </summary>
    public long MaxSevenZipParallelFolderBytes
    {
        get => maxSevenZipParallelFolderBytes;
        set =>
            maxSevenZipParallelFolderBytes =
                value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>
    /// Validate available entry checksums on full reads and extraction. Defaults to true.
    /// Disabling this does not disable authentication or integrity checks required by a decoder.
    /// </summary>
    public bool CheckCrc { get; set; } = true;

    /// <summary>
    /// Password for encrypted archives.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Disable checking for incomplete archives.
    /// </summary>
    public bool DisableCheckIncomplete { get; set; }

    /// <summary>
    /// Buffer size for stream operations.
    /// </summary>
    public int BufferSize { get; set; } = Constants.BufferSize;

    /// <summary>
    /// Provide an archive extension hint without the leading period, such as tar.gz or zip.
    /// A 7z hint makes seekable archive detection try the 7z signature first.
    /// </summary>
    public string? ExtensionHint { get; set; }

    /// <summary>
    /// An optional progress reporter for tracking extraction operations.
    /// When set, progress updates will be reported as entries are extracted.
    /// </summary>
    public IProgress<ProgressReport>? Progress { get; set; }

    /// <summary>
    /// Size of the rewindable buffer for non-seekable streams.
    /// Used during format detection to enable multiple rewinds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When opening archives from non-seekable streams (network streams, pipes,
    /// compressed streams), SharpCompress uses a ring buffer to enable format
    /// auto-detection. This buffer allows the library to try multiple decoders
    /// by rewinding and re-reading the same data.
    /// </para>
    /// <para>
    /// <b>Default:</b> <see cref="Constants.RewindableBufferSize"/>.
    /// With <see cref="LookForHeader"/> enabled, reader auto-detection defaults to at least
    /// 4 MiB plus the RAR signature size so it can replay the entire search.
    /// </para>
    /// <para>
    /// <b>Typical usage:</b> 500-1000 bytes for most archives
    /// </para>
    /// <para>
    /// <b>Increase if:</b>
    /// <list type="bullet">
    /// <item>Using a custom buffer size for embedded RAR archives; it must hold the prefix and signature.</item>
    /// <item>Format detection fails with "recording anchor" errors</item>
    /// <item>Using custom formats with large headers</item>
    /// <item>Recognizing a TAR header split across GZip members with large optional headers.</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>Memory impact:</b> Buffer is allocated for non-seekable streams only.
    /// Seekable streams (FileStream, MemoryStream) use zero-copy seeking instead.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// // For self-extracting RAR archives, use the default buffer for the larger search
    /// var options = new ReaderOptions
    /// {
    ///     LookForHeader = true
    /// };
    /// using var reader = ReaderFactory.OpenReader(networkStream, options);
    /// </code>
    /// </example>
    public int? RewindableBufferSize { get; set; }

    /// <summary>
    /// Registry of compression providers.
    /// Defaults to <see cref="CompressionProviderRegistry.Default" /> but can be replaced with custom implementations, such as
    /// System.IO.Compression for Deflate/GZip on modern .NET.
    /// Standalone GZip reads use the built-in DEFLATE decoder in place of
    /// SystemDeflateCompressionProvider to read concatenated members.
    /// </summary>
    public CompressionProviderRegistry Providers { get; set; } =
        CompressionProviderRegistry.Default;

    /// <summary>
    /// When true, opts in to a format's optional parallel decode (extracting ZIP entries or 7-Zip
    /// folders to a directory, decoding 7-Zip LZMA2 blocks, or ahead-of-time WinZip AES key derivation when
    /// reading Zip archives forward-only). Formats that do not implement parallel decoding
    /// ignore this setting. Default is false (sequential decode).
    /// </summary>
    public bool EnableParallelism { get; set; }

    /// <summary>
    /// Creates a new ReaderOptions instance with default values.
    /// </summary>
    public ReaderOptions() { }

    /// <summary>
    /// Gets ReaderOptions configured for caller-provided streams.
    /// </summary>
    internal static ReaderOptions Default => new();

    public static ReaderOptions ForExternalStream => Default.WithLeaveStreamOpen(true);

    /// <summary>
    /// Gets ReaderOptions configured for file-based overloads that open their own stream.
    /// </summary>
    public static ReaderOptions ForFilePath => Default;

    /// <summary>
    /// Creates ReaderOptions for reading encrypted archives.
    /// </summary>
    /// <param name="password">The password for encrypted archives.</param>
    public static ReaderOptions ForEncryptedArchive(string? password = null) =>
        Default.WithPassword(password);

    /// <summary>
    /// Creates ReaderOptions for archives with custom character encoding.
    /// </summary>
    /// <param name="encoding">The encoding for archive entry names.</param>
    public static ReaderOptions ForEncoding(IArchiveEncoding encoding) =>
        Default.WithArchiveEncoding(encoding);

    /// <summary>
    /// Creates ReaderOptions for self-extracting archives that require header search.
    /// </summary>
    public static ReaderOptions ForSelfExtractingArchive(string? password = null) =>
        Default
            .WithLookForHeader(true)
            .WithPassword(password)
            .WithRewindableBufferSize(MarkHeader.SfxProbeSize);

    // Note: Parameterized constructors have been removed.
    // Use fluent With*() helpers or object initializers instead:
    // new ReaderOptions().WithPassword("secret").WithLookForHeader(true)
    // or
    // new ReaderOptions { Password = "secret", LookForHeader = true }
}
