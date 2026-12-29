using System;
using SharpCompress.Common.Options;

namespace SharpCompress.Common;

/// <summary>
/// Options for configuring extraction behavior when extracting archive entries.
/// </summary>
/// <remarks>
/// Configure extraction behavior with constructors, property setters, or the <c>with</c> expression:
/// <code>
/// var options = new ExtractionOptions { Overwrite = false };
/// options = options with { PreserveFileTime = true };
/// </code>
/// </remarks>
public sealed record ExtractionOptions : IExtractionOptions
{
    /// <summary>
    /// Overwrite target if it exists.
    /// <para><b>Breaking change:</b> Default changed from false to true in version 0.40.0.</para>
    /// </summary>
    public bool Overwrite { get; set; } = true;

    /// <summary>
    /// Extract with internal directory structure.
    /// <para><b>Breaking change:</b> Default changed from false to true in version 0.40.0.</para>
    /// </summary>
    public bool ExtractFullPath { get; set; } = true;

    /// <summary>
    /// Maximum directory levels below the extraction root when preserving paths.
    /// Defaults to 64. Zero permits only root files; null disables the limit.
    /// </summary>
    public int? MaxDirectoryDepth { get; set; } = 64;

    /// <summary>
    /// Preserve file time.
    /// <para><b>Breaking change:</b> Default changed from false to true in version 0.40.0.</para>
    /// </summary>
    public bool PreserveFileTime { get; set; } = true;

    /// <summary>
    /// Preserve windows file attributes.
    /// </summary>
    public bool PreserveAttributes { get; set; }

    /// <summary>
    /// Buffer size for extraction stream copy operations.
    /// </summary>
    public int BufferSize { get; set; } = Constants.BufferSize;

    /// <summary>
    /// Maximum number of bytes written for an individual entry. Null (the default) means
    /// unlimited. Zero allows empty entries but no payload bytes.
    /// </summary>
    public long? MaxEntryBytes { get; set; }

    /// <summary>
    /// Maximum number of bytes written across all entries in one extraction operation.
    /// Null (the default) means unlimited. Separate extraction calls have separate budgets.
    /// </summary>
    public long? MaxTotalBytes { get; set; }

    /// <summary>
    /// Validate archive entry checksums during extraction when checksum metadata is available.
    /// </summary>
    /// <remarks>
    /// Formats without payload checksums skip this validation. Compression-format integrity
    /// checks that are required to decode data may still fail even when this is disabled.
    /// </remarks>
    public bool CheckCrc { get; set; } = true;

    /// <summary>
    /// Delegate for writing symbolic links to disk.
    /// The first parameter is the source path (where the symlink is created).
    /// The second parameter is the target path (what the symlink refers to).
    /// </summary>
    /// <remarks>
    /// <b>Breaking change:</b> Changed from field to property in version 0.40.0.
    /// If no handler is provided, symbolic links are silently skipped during extraction.
    /// Directory extraction rejects targets outside the destination directory and targets with
    /// ".." after a named path component. It does not follow links or reparse points in later
    /// entry paths. For single-file extraction, the handler must validate the target.
    /// </remarks>
    public Action<string, string>? SymbolicLinkHandler { get; set; }

    /// <summary>
    /// Creates a new ExtractionOptions instance with default values.
    /// </summary>
    public ExtractionOptions() { }

    /// <summary>
    /// Creates a new ExtractionOptions instance with the specified overwrite behavior.
    /// </summary>
    /// <param name="overwrite">Whether to overwrite existing files.</param>
    public ExtractionOptions(bool overwrite) => Overwrite = overwrite;

    /// <summary>
    /// Creates a new ExtractionOptions instance with the specified extraction path and overwrite behavior.
    /// </summary>
    /// <param name="extractFullPath">Whether to preserve directory structure.</param>
    /// <param name="overwrite">Whether to overwrite existing files.</param>
    public ExtractionOptions(bool extractFullPath, bool overwrite)
    {
        ExtractFullPath = extractFullPath;
        Overwrite = overwrite;
    }

    /// <summary>
    /// Creates a new ExtractionOptions instance with the specified extraction path, overwrite behavior, and file time preservation.
    /// </summary>
    /// <param name="extractFullPath">Whether to preserve directory structure.</param>
    /// <param name="overwrite">Whether to overwrite existing files.</param>
    /// <param name="preserveFileTime">Whether to preserve file modification times.</param>
    public ExtractionOptions(bool extractFullPath, bool overwrite, bool preserveFileTime)
    {
        ExtractFullPath = extractFullPath;
        Overwrite = overwrite;
        PreserveFileTime = preserveFileTime;
    }

    /// <summary>
    /// Gets an ExtractionOptions instance configured for safe extraction (no overwrite).
    /// </summary>
    public static ExtractionOptions SafeExtract => new(overwrite: false);

    /// <summary>
    /// Gets an ExtractionOptions instance configured for flat extraction (no directory structure).
    /// </summary>
    public static ExtractionOptions FlatExtract => new(extractFullPath: false, overwrite: true);

    /// <summary>
    /// Gets an ExtractionOptions instance configured to preserve timestamps and attributes.
    /// </summary>
    public static ExtractionOptions PreserveMetadata =>
        new() { PreserveFileTime = true, PreserveAttributes = true };
}
