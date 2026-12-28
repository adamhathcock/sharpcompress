using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Tar;
using SharpCompress.Compressors.Deflate;
using SharpCompress.IO;
using SharpCompress.Providers;

namespace SharpCompress.Readers.Tar;

public partial class TarReader : AbstractReader<TarEntry, TarVolume>
{
    private readonly CompressionType compressionType;
    private readonly Stream? ownedSource;
    private Stream? decoder;
    private bool disposed;

    internal TarReader(
        Stream stream,
        ReaderOptions options,
        CompressionType compressionType,
        Stream? ownedSource = null,
        Stream? decodedProbe = null
    )
        : base(options, ArchiveType.Tar)
    {
        this.compressionType = compressionType;
        this.ownedSource = ownedSource;
        decoder = decodedProbe;
        ReusesProbe = decodedProbe is not null;
        // A live decoder may have read ahead. Only its decoded header is replayed.
        Volume = new TarVolume(stream, options, rewind: decodedProbe is null);
    }

    public override TarVolume Volume { get; }
    internal bool ReusesProbe { get; }

    // Detach before disposal: validation can throw, and reader disposal must not retry it.
    private Stream? TakeDecoder(bool reachedEnd)
    {
        var stream = decoder;
        decoder = null;
        if (!reachedEnd && stream is GZipStream gzip)
        {
            // A partial read leaves compressed data where Dispose expects the trailer.
            gzip.BaseStream.SkipTrailerValidation = true;
        }
        return stream;
    }

    public override void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        try
        {
            try
            {
                TakeDecoder(reachedEnd: false)?.Dispose();
            }
            finally
            {
                base.Dispose();
            }
        }
        finally
        {
            ownedSource?.Dispose();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        try
        {
            try
            {
                if (TakeDecoder(reachedEnd: false) is { } stream)
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                await base.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (ownedSource is not null)
            {
                await ownedSource.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    protected override Stream RequestInitialStream()
    {
        if (decoder is not null)
        {
            return decoder;
        }
        var stream = base.RequestInitialStream();
        if (compressionType == CompressionType.None)
        {
            return stream;
        }
        // GetEntries disposes the decompressor at the end of the archive; the volume's
        // stream must stay open until the reader itself is disposed.
        var source = SharpCompressStream.CreateNonDisposing(stream);

        var providers = Options.Providers;

        return compressionType switch
        {
            CompressionType.BZip2 => providers.CreateDecompressStream(
                CompressionType.BZip2,
                source
            ),
            CompressionType.GZip => providers.CreateDecompressStream(
                CompressionType.GZip,
                source,
                CompressionContext.FromStream(stream).WithReaderOptions(Options)
            ),
            CompressionType.ZStandard => providers.CreateDecompressStream(
                CompressionType.ZStandard,
                source
            ),
            CompressionType.LZip => providers.CreateDecompressStream(CompressionType.LZip, source),
            CompressionType.Xz => providers.CreateDecompressStream(CompressionType.Xz, source),
            CompressionType.Lzw => providers.CreateDecompressStream(CompressionType.Lzw, source),
            _ => throw new NotSupportedException("Invalid compression type: " + compressionType),
        };
    }

    protected override ValueTask<Stream> RequestInitialStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (decoder is not null)
        {
            // Replaying the buffered header can complete without any cancellable I/O.
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<Stream>(decoder);
        }
        var stream = base.RequestInitialStream();
        if (compressionType == CompressionType.None)
        {
            return new ValueTask<Stream>(stream);
        }
        // See RequestInitialStream: the decompressor is disposed at the end of the archive.
        var source = SharpCompressStream.CreateNonDisposing(stream);
        var providers = Options.Providers;

        return compressionType switch
        {
            CompressionType.BZip2 => providers.CreateDecompressStreamAsync(
                CompressionType.BZip2,
                source,
                cancellationToken
            ),
            CompressionType.GZip => providers.CreateDecompressStreamAsync(
                CompressionType.GZip,
                source,
                CompressionContext.FromStream(stream).WithReaderOptions(Options),
                cancellationToken
            ),
            CompressionType.ZStandard => providers.CreateDecompressStreamAsync(
                CompressionType.ZStandard,
                source,
                cancellationToken
            ),
            CompressionType.LZip => providers.CreateDecompressStreamAsync(
                CompressionType.LZip,
                source,
                cancellationToken
            ),
            CompressionType.Xz => providers.CreateDecompressStreamAsync(
                CompressionType.Xz,
                source,
                cancellationToken
            ),
            CompressionType.Lzw => providers.CreateDecompressStreamAsync(
                CompressionType.Lzw,
                source,
                cancellationToken
            ),
            _ => throw new NotSupportedException("Invalid compression type: " + compressionType),
        };
    }

    // LZW has no check and LZip skips trailer validation on the TAR reader's probe stream.
    private bool ChecksCompressedStreamEnd =>
        compressionType
            is CompressionType.GZip
                or CompressionType.BZip2
                or CompressionType.Xz
                or CompressionType.ZStandard;

    // Ordinary TAR record padding is small. Bound the work needed to reach the trailer
    // when unrelated compressed data follows the TAR end marker.
    private const int MaxTrailingBytes = 1 << 20;
}
