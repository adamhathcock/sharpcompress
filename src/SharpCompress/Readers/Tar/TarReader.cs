using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Tar;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.Lzw;
using SharpCompress.Compressors.Xz;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.IO;
using SharpCompress.Providers;

namespace SharpCompress.Readers.Tar;

public partial class TarReader : AbstractReader<TarEntry, TarVolume>
{
    private readonly CompressionType compressionType;
    private readonly Stream? ownedSource;
    private readonly Stream? decodedProbe;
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
        this.decodedProbe = decodedProbe;
        // A live decoder may have read ahead. Only its decoded header is replayed.
        Volume = new TarVolume(stream, options, rewind: decodedProbe is null);
    }

    public override TarVolume Volume { get; }
    internal bool ReusesProbe => decodedProbe is not null;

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
                decodedProbe?.Dispose();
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
                if (decodedProbe is not null)
                {
                    await decodedProbe.DisposeAsyncCompat().ConfigureAwait(false);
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
                await ownedSource.DisposeAsyncCompat().ConfigureAwait(false);
            }
        }
    }

    protected override Stream RequestInitialStream()
    {
        if (decodedProbe is not null)
        {
            return decodedProbe;
        }
        var stream = base.RequestInitialStream();

        var providers = Options.Providers;

        return compressionType switch
        {
            CompressionType.BZip2 => providers.CreateDecompressStream(
                CompressionType.BZip2,
                stream
            ),
            CompressionType.GZip => providers.CreateDecompressStream(
                CompressionType.GZip,
                stream,
                CompressionContext.FromStream(stream).WithReaderOptions(Options)
            ),
            CompressionType.ZStandard => providers.CreateDecompressStream(
                CompressionType.ZStandard,
                stream
            ),
            CompressionType.LZip => providers.CreateDecompressStream(CompressionType.LZip, stream),
            CompressionType.Xz => providers.CreateDecompressStream(CompressionType.Xz, stream),
            CompressionType.Lzw => providers.CreateDecompressStream(CompressionType.Lzw, stream),
            CompressionType.None => stream,
            _ => throw new NotSupportedException("Invalid compression type: " + compressionType),
        };
    }

    protected override ValueTask<Stream> RequestInitialStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (decodedProbe is not null)
        {
            // Replaying the buffered header can complete without any cancellable I/O.
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<Stream>(decodedProbe);
        }
        var stream = base.RequestInitialStream();
        var providers = Options.Providers;

        return compressionType switch
        {
            CompressionType.BZip2 => providers.CreateDecompressStreamAsync(
                CompressionType.BZip2,
                stream,
                cancellationToken
            ),
            CompressionType.GZip => providers.CreateDecompressStreamAsync(
                CompressionType.GZip,
                stream,
                CompressionContext.FromStream(stream).WithReaderOptions(Options),
                cancellationToken
            ),
            CompressionType.ZStandard => providers.CreateDecompressStreamAsync(
                CompressionType.ZStandard,
                stream,
                cancellationToken
            ),
            CompressionType.LZip => providers.CreateDecompressStreamAsync(
                CompressionType.LZip,
                stream,
                cancellationToken
            ),
            CompressionType.Xz => providers.CreateDecompressStreamAsync(
                CompressionType.Xz,
                stream,
                cancellationToken
            ),
            CompressionType.Lzw => providers.CreateDecompressStreamAsync(
                CompressionType.Lzw,
                stream,
                cancellationToken
            ),
            CompressionType.None => new ValueTask<Stream>(stream),
            _ => throw new NotSupportedException("Invalid compression type: " + compressionType),
        };
    }

    protected override IEnumerable<TarEntry> GetEntries(Stream stream) =>
        TarEntry.GetEntries(
            StreamingMode.Streaming,
            stream,
            compressionType,
            Options.ArchiveEncoding,
            Options
        );
}
