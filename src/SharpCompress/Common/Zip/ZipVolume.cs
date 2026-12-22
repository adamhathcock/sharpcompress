using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.Compressors.PPMd.I1;
using SharpCompress.Providers;
using SharpCompress.Providers.Default;
using SharpCompress.Readers;

namespace SharpCompress.Common.Zip;

public class ZipVolume : Volume
{
    private DecoderArenaCache? _decoderCache;
    private CompressionProviderRegistry? _ppmdProviders;

    public ZipVolume(Stream stream, ReaderOptions readerOptions, int index = 0)
        : base(stream, readerOptions, index) { }

    public string? Comment { get; internal set; }

    internal ReaderOptions Options => ReaderOptions;

    internal CompressionProviderRegistry GetProviders(ZipFileEntry header)
    {
        var providers = ReaderOptions.Providers;
        if (
            header.CompressionMethod != ZipCompressionMethod.PPMd
            || header.IsEncrypted
            || providers.GetProvider(CompressionType.PPMd) is not PpmdCompressingProvider
        )
        {
            return providers;
        }

        // Scope reuse to this volume, never the global registry or caller's options.
        if (_ppmdProviders is null)
        {
            _decoderCache = new DecoderArenaCache();
            _ppmdProviders = providers.With(
                new PpmdCompressingProvider { DecoderCache = _decoderCache }
            );
        }
        return _ppmdProviders;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _decoderCache?.Close();
        }
        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync()
    {
        _decoderCache?.Close();
        return base.DisposeAsync();
    }
}
