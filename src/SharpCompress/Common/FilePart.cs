using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common;

public abstract class FilePart
{
    protected FilePart(IArchiveEncoding archiveEncoding) => ArchiveEncoding = archiveEncoding;

    internal IArchiveEncoding ArchiveEncoding { get; }

    internal abstract string? FilePartName { get; }
    public int Index { get; set; }

    internal abstract Stream? GetCompressedStream();
    internal abstract Stream? GetRawStream();
    internal bool Skipped { get; set; }

    /// <summary>
    /// False if a reader can move to the next entry without reading the data of this one.
    /// </summary>
    internal virtual bool NeedsSkip => true;

    internal virtual ValueTask<Stream?> GetCompressedStreamAsync(
        CancellationToken cancellationToken = default
    ) => new(GetCompressedStream());
}
