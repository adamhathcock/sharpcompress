using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Tar;
using SharpCompress.Common.Tar.Headers;
using SharpCompress.IO;
using SharpCompress.Providers;

namespace SharpCompress.Writers.Tar;

public partial class TarWriter
{
    /// <summary>
    /// Asynchronously disposes the writer, writing the archive finalization record if required.
    /// </summary>
    public override async ValueTask DisposeAsync()
    {
        if (_isDisposed)
        {
            return;
        }
        GC.SuppressFinalize(this);
        _isDisposed = true;

        if (_finalizeArchiveOnClose)
        {
            await OutputStream
                .NotNull()
                .WriteAsync(TarHeader.ZeroPadding, 0, TarHeader.ZeroPadding.Length)
                .ConfigureAwait(false);
        }
        if (OutputStream is IFinishable finishable)
        {
            await finishable.FinishAsync(CancellationToken.None).ConfigureAwait(false);
        }
        if (OutputStream is IAsyncDisposable asyncDisposableOutputStream)
        {
            await asyncDisposableOutputStream.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            OutputStream?.Dispose();
        }
        // base.DisposeAsync() is a no-op since _isDisposed is already set
        await base.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Asynchronously writes a directory entry to the TAR archive.
    /// </summary>
    public override ValueTask WriteDirectoryAsync(
        string directoryName,
        DateTime? modificationTime,
        CancellationToken cancellationToken = default
    ) => WriteDirectoryAsync(directoryName, modificationTime, null, cancellationToken);

    internal async ValueTask WriteDirectoryAsync(
        string directoryName,
        DateTime? modificationTime,
        TarEntryMetadata? metadata,
        CancellationToken cancellationToken = default
    )
    {
        var normalizedName = NormalizeDirectoryName(directoryName);
        if (string.IsNullOrEmpty(normalizedName))
        {
            return;
        }

        var header = new TarHeader(WriterOptions.ArchiveEncoding, _headerFormat);
        header.LastModifiedTime = modificationTime ?? TarHeader.EPOCH;
        header.Name = normalizedName;
        header.Size = 0;
        header.EntryType = EntryType.Directory;
        header.Metadata = metadata;
        await header
            .WriteAsync(OutputStream.NotNull(), HeaderBuffer, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a seekable source using its full length. Rewind it first or use the
    /// overload with an explicit byte count to write from a nonzero position.
    /// </summary>
    public override async ValueTask WriteAsync(
        string filename,
        Stream source,
        DateTime? modificationTime,
        CancellationToken cancellationToken = default
    ) =>
        await WriteAsync(filename, source, modificationTime, null, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Writes <paramref name="size"/> bytes starting at the current source position.
    /// A null size uses the full stream length and requires a seekable source.
    /// </summary>
    /// <exception cref="ArchiveOperationException">
    /// The source ended early. Discard the output because the header has already been written.
    /// </exception>
    public ValueTask WriteAsync(
        string filename,
        Stream source,
        DateTime? modificationTime,
        long? size,
        CancellationToken cancellationToken = default
    ) => WriteAsync(filename, source, modificationTime, size, null, null, cancellationToken);

    internal async ValueTask WriteAsync(
        string filename,
        Stream source,
        DateTime? modificationTime,
        long? size,
        TarEntryMetadata? metadata,
        TarHeader? link = null,
        CancellationToken cancellationToken = default
    )
    {
        if (!source.CanSeek && size is null)
        {
            throw new ArgumentException("Seekable stream is required if no size is given.");
        }

        var realSize = size ?? source.Length;

        var header = new TarHeader(WriterOptions.ArchiveEncoding, _headerFormat);

        header.LastModifiedTime = modificationTime ?? TarHeader.EPOCH;
        header.Name = NormalizeFilename(filename);
        header.Size = realSize;
        header.Metadata = metadata;
        SetLink(header, link);
        await header
            .WriteAsync(OutputStream.NotNull(), HeaderBuffer, cancellationToken)
            .ConfigureAwait(false);
        var progressStream = WrapWithProgress(source, filename);
        var written = await progressStream
            .TransferToAsync(
                OutputStream.NotNull(),
                realSize,
                WriterOptions.BufferSize,
                cancellationToken
            )
            .ConfigureAwait(false);
        ThrowIfShort(filename, written, realSize);
        await PadTo512Async(written, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask PadTo512Async(long size, CancellationToken cancellationToken = default)
    {
        var zeros = unchecked((int)(((size + 511L) & ~511L) - size));
        if (zeros > 0)
        {
            await OutputStream
                .NotNull()
                .WriteAsync(TarHeader.ZeroPadding, 0, zeros, cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
