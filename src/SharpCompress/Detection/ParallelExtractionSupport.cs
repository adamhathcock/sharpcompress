using SharpCompress.Readers;

namespace SharpCompress.Detection;

/// <summary>
/// Describes whether <see cref="ReaderOptions.EnableParallelism"/> can speed up the extraction of
/// an archive that is opened from a file.
/// </summary>
public enum ParallelExtractionSupport
{
    /// <summary>
    /// Extraction is always sequential.
    /// </summary>
    No,

    /// <summary>
    /// The layout allows parallel decoding, but the compressed data decides whether it is used.
    /// </summary>
    Maybe,

    /// <summary>
    /// Entries, or the folders of a 7z archive, can be extracted at the same time.
    /// </summary>
    Yes,
}
