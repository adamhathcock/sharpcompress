using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Factories;
using SharpCompress.IO;
using SharpCompress.Readers;

namespace SharpCompress.Common.SingleFile;

internal sealed class SingleFilePart(
    Stream stream,
    string name,
    CompressionType compressionType,
    ReaderOptions options
) : FilePart(options.ArchiveEncoding)
{
    internal CompressionType CompressionType => compressionType;

    internal override string FilePartName => name;

    // Without a compression context the providers read all concatenated streams of the file.
    internal override Stream GetCompressedStream() =>
        options.Providers.CreateDecompressStream(compressionType, CreateSource(stream));

    internal override async ValueTask<Stream?> GetCompressedStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        var source = stream;
        if (compressionType == CompressionType.LZip && source is SharpCompressStream buffered)
        {
            source = await TarFactory
                .BufferLZipHeaderAsync(buffered, cancellationToken)
                .ConfigureAwait(false);
        }
        return await options
            .Providers.CreateDecompressStreamAsync(
                compressionType,
                CreateSource(source),
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    // LZipStream does not verify the checksum if it reads from a SharpCompressStream.
    private Stream CreateSource(Stream source) =>
        compressionType == CompressionType.LZip
            ? new ReadOnlySubStream(source, long.MaxValue, leaveOpen: false)
            : source;

    internal override Stream GetRawStream() => stream;
}
