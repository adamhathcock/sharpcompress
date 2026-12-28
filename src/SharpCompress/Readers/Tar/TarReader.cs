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
                    await decodedProbe.DisposeAsync().ConfigureAwait(false);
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
        if (decodedProbe is not null)
        {
            return decodedProbe;
        }
        var stream = base.RequestInitialStream();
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
            CompressionType.None => new ValueTask<Stream>(stream),
            _ => throw new NotSupportedException("Invalid compression type: " + compressionType),
        };
    }

    /// <summary>
    /// Whether the end of the archive is followed by a check of the compressed stream's
    /// trailer. LZW has no integrity check, and an uncompressed TAR may be followed by
    /// unrelated data, so neither is read past the end-of-archive marker.
    /// </summary>
    private bool ChecksCompressedStreamEnd =>
        compressionType is not (CompressionType.None or CompressionType.Lzw);

    protected override IEnumerable<TarEntry> GetEntries(Stream stream)
    {
        var entries = TarEntry.GetEntries(
            StreamingMode.Streaming,
            stream,
            compressionType,
            Options.ArchiveEncoding,
            Options
        );
        foreach (var entry in entries)
        {
            yield return entry;
        }

        // Only reached when the caller reads to the end of the archive, not when it stops
        // early. The decompressor checks its trailer (CRC, sizes) only once it reaches the
        // end of its data, so read the record padding after the end-of-archive marker.
        // GZipStream checks its trailer on dispose; the source was wrapped to stay open.
        if (ChecksCompressedStreamEnd && ReadToEndWithinLimit(stream))
        {
            stream.Dispose();
        }
    }

    /// <summary>
    /// How much decompressed data after the end-of-archive marker is read to reach the
    /// compressed stream's trailer. Normally this is only record padding (10 KiB for GNU tar);
    /// a longer tail is left unread and unchecked, so a decompression bomb appended after
    /// the marker cannot make the reader decompress it.
    /// </summary>
    private const int MaxTrailingBytes = 1 << 20;

    private static bool ReadToEndWithinLimit(Stream stream)
    {
        var buffer = new byte[16384];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > MaxTrailingBytes)
            {
                return false;
            }
        }
        return true;
    }
}
