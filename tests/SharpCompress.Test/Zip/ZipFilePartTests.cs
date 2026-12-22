using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;
using SharpCompress.Providers;
using SharpCompress.Providers.Default;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipFilePartTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ppmd_Cache_Is_Local_To_The_Volume_And_Closed_On_Disposal(bool useAsync)
    {
        var options = ReaderOptions.ForExternalStream;
        using var stream = new MemoryStream();
        var volume = new ZipVolume(stream, options);
        var header = new LocalEntryHeader(options.ArchiveEncoding)
        {
            CompressionMethod = ZipCompressionMethod.PPMd,
        };
        var providers = volume.GetProviders(header);
        Assert.Same(providers, volume.GetProviders(header));
        Assert.NotSame(options.Providers, providers);
        var provider = Assert.IsType<PpmdCompressingProvider>(
            providers.GetProvider(CompressionType.PPMd)
        );
        var cache = provider.DecoderCache;
        Assert.NotNull(cache);
        using var other = new ZipVolume(stream, options);
        Assert.NotSame(providers, other.GetProviders(header));
        header.Flags = HeaderFlags.Encrypted;
        Assert.Same(options.Providers, volume.GetProviders(header));
        cache.Return(new byte[1024]);
        if (useAsync)
        {
            await volume.DisposeAsync();
        }
        else
        {
            volume.Dispose();
        }
        Assert.Null(cache.Take(1024));
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void GetCryptoStream_Bounds_Known_Size_Zip64_Entries()
    {
        var header = new DirectoryEntryHeader(new ArchiveEncoding())
        {
            Name = "entry.bin",
            CompressionMethod = ZipCompressionMethod.None,
            CompressedSize = uint.MaxValue,
            UncompressedSize = uint.MaxValue,
        };

        using var backingStream = new MemoryStream([1, 2, 3, 4, 5], writable: false);
        var part = new TestZipFilePart(header, backingStream);

        using var cryptoStream = part.OpenCryptoStream();

        Assert.IsType<ReadOnlySubStream>(cryptoStream);
    }

    [Fact]
    public void GetCryptoStream_Leaves_DataDescriptor_Entries_Unbounded_When_Size_Is_Unknown()
    {
        var header = new DirectoryEntryHeader(new ArchiveEncoding())
        {
            Name = "entry.bin",
            CompressionMethod = ZipCompressionMethod.None,
            CompressedSize = 0,
            UncompressedSize = 0,
            Flags = HeaderFlags.UsePostDataDescriptor,
        };

        using var backingStream = new MemoryStream([1, 2, 3, 4, 5], writable: false);
        var part = new TestZipFilePart(header, backingStream);

        using var cryptoStream = part.OpenCryptoStream();

        Assert.IsNotType<ReadOnlySubStream>(cryptoStream);
    }

    private sealed class TestZipFilePart(ZipFileEntry header, Stream stream)
        : ZipFilePart(header, stream, CompressionProviderRegistry.Default)
    {
        public Stream OpenCryptoStream() => GetCryptoStream(CreateBaseStream());

        protected override Stream CreateBaseStream() => BaseStream;
    }
}
