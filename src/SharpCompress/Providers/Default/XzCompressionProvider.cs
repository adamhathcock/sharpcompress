using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.Xz;

namespace SharpCompress.Providers.Default;

/// <summary>
/// Provides XZ compression decompression using SharpCompress's internal implementation.
/// Note: Compression is not supported by this provider.
/// </summary>
public sealed class XzCompressionProvider : DecompressionOnlyProviderBase
{
    public override CompressionType CompressionType => CompressionType.Xz;
    protected override string CompressionNotSupportedMessage =>
        "XZ compression is not supported by SharpCompress's internal implementation.";

    // Without a context the source is a whole file, as in Tar.XZ. It can hold several
    // concatenated streams.
    public override Stream CreateDecompressStream(Stream source) => new XZStream(source);

    // With a context the source is an entry, and other data can follow its only stream.
    public override Stream CreateDecompressStream(Stream source, CompressionContext context) =>
        new XZStream(source, decompressConcatenated: false);

    public override ValueTask<Stream> CreateDecompressStreamAsync(
        Stream source,
        CompressionContext context,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<Stream>(CreateDecompressStream(source, context));
    }
}
