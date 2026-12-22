using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;
using SharpCompress.IO;

namespace SharpCompress.Providers.Default;

/// <summary>
/// Provides BZip2 compression using SharpCompress's internal implementation.
/// </summary>
public sealed class BZip2CompressionProvider : CompressionProviderBase
{
    public override CompressionType CompressionType => CompressionType.BZip2;
    public override bool SupportsCompression => true;
    public override bool SupportsDecompression => true;

    public override Stream CreateCompressStream(Stream destination, int compressionLevel)
    {
        // BZip2 doesn't use compressionLevel parameter in this implementation
        return BZip2Stream.Create(destination, CompressionMode.Compress, false);
    }

    public override async ValueTask<Stream> CreateCompressStreamAsync(
        Stream destination,
        int compressionLevel,
        CancellationToken cancellationToken = default
    )
    {
        // BZip2 doesn't use compressionLevel parameter in this implementation
        return await BZip2Stream
            .CreateAsync(
                destination,
                CompressionMode.Compress,
                false,
                false,
                cancellationToken: cancellationToken
            )
            .ConfigureAwait(false);
    }

    // Without a context the source is a whole file, as in Tar.BZip2. It can hold several
    // concatenated streams: pbzip2 writes one for each part of its input.
    public override Stream CreateDecompressStream(Stream source) =>
        BZip2Stream.Create(source, CompressionMode.Decompress, true);

    // With a context the source is an entry, and other data can follow its only stream.
    public override Stream CreateDecompressStream(Stream source, CompressionContext context) =>
        BZip2Stream.Create(source, CompressionMode.Decompress, false);

    public override ValueTask<Stream> CreateDecompressStreamAsync(
        Stream source,
        CancellationToken cancellationToken = default
    ) => CreateDecompressStreamAsync(source, true, cancellationToken);

    private static async ValueTask<Stream> CreateDecompressStreamAsync(
        Stream source,
        bool decompressConcatenated,
        CancellationToken cancellationToken
    ) =>
        await BZip2Stream
            .CreateAsync(
                source,
                CompressionMode.Decompress,
                decompressConcatenated,
                cancellationToken: cancellationToken
            )
            .ConfigureAwait(false);

    public override async ValueTask<Stream> CreateDecompressStreamAsync(
        Stream source,
        CompressionContext context,
        CancellationToken cancellationToken = default
    )
    {
        if (source is not ReadOnlySubStream || context.InputSize <= 0)
        {
            return await CreateDecompressStreamAsync(source, false, cancellationToken)
                .ConfigureAwait(false);
        }

        // Only read ahead inside an explicitly bounded entry. Standalone members and
        // streaming ZIP entries without a known size must leave any following bytes alone.
        var buffered = new BufferedSubStream(
            source,
            origin: 0,
            context.InputSize,
            ArrayPool<byte>.Shared,
            leaveOpen: false,
            bufferSize: (int)Math.Min(16 * 1024, context.InputSize)
        );
        try
        {
            return await CreateDecompressStreamAsync(buffered, false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            await buffered.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
