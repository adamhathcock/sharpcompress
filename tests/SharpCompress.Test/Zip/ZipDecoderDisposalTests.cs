using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Compressors;
using SharpCompress.Compressors.PPMd.I1;
using SharpCompress.IO;
using SharpCompress.Providers;
using SharpCompress.Providers.Default;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipDecoderDisposalTests
{
    private const int Size = 20_000;

    public static TheoryData<bool, bool, bool> Layouts()
    {
        var data = new TheoryData<bool, bool, bool>();
        foreach (var zip64 in new[] { false, true })
        {
            foreach (var descriptor in new[] { false, true })
            {
                foreach (var leaveOpen in new[] { false, true })
                {
                    data.Add(zip64, descriptor, leaveOpen);
                }
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Ppmd_Decoders_Are_Disposed_Once(bool zip64, bool descriptor, bool leaveOpen)
    {
        var token = TestContext.Current.CancellationToken;
        var zip = CreateZip(zip64, descriptor);

        await Check(leaveOpen, (input, options) =>
        {
            using var archive = ZipArchive.OpenArchive(input, options);
            return Task.FromResult(
                archive.Entries.Select(entry => ReadAndClose(entry.OpenEntryStream())).ToList()
            );
        });
        await Check(leaveOpen, async (input, options) =>
        {
            await using var archive = await ZipArchive.OpenAsyncArchive(input, options, token);
            var actual = new List<byte[]>();
            await foreach (var entry in archive.EntriesAsync)
            {
                actual.Add(await ReadAndCloseAsync(await entry.OpenEntryStreamAsync(token)));
            }
            return actual;
        });
        await Check(leaveOpen, (input, options) =>
        {
            using var reader = ReaderFactory.OpenReader(input, options);
            var actual = new List<byte[]>();
            while (reader.MoveToNextEntry())
            {
                actual.Add(ReadAndClose(reader.OpenEntryStream()));
            }
            return Task.FromResult(actual);
        });
        await Check(leaveOpen, async (input, options) =>
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(input, options, token);
            var actual = new List<byte[]>();
            while (await reader.MoveToNextEntryAsync(token))
            {
                actual.Add(await ReadAndCloseAsync(await reader.OpenEntryStreamAsync(token)));
            }
            return actual;
        });

        async Task Check(bool leaveStreamOpen, Func<Stream, ReaderOptions, Task<List<byte[]>>> read)
        {
            var provider = new CountingProvider();
            using var input = new MemoryStream(zip);
            var options = new ReaderOptions
            {
                LeaveStreamOpen = leaveStreamOpen,
                Providers = CompressionProviderRegistry.Default.With(provider),
            };
            Assert.Equal([CreateData(0), CreateData(1)], await read(input, options));
            Assert.Equal([1, 1], provider.Decoders.Select(x => x.DisposeCount));
            Assert.Equal(leaveStreamOpen, input.CanRead);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ppmd_Descriptor_Entries_Share_One_Dictionary(bool useAsync)
    {
        var token = TestContext.Current.CancellationToken;
        using var archive = (ZipArchive)
            ZipArchive.OpenArchive(new MemoryStream(CreateZip(zip64: false, descriptor: true)));
        var dictionaries = new List<byte[]>();
        foreach (var entry in archive.Entries)
        {
            if (useAsync)
            {
                await ReadAndCloseAsync(await entry.OpenEntryStreamAsync(token));
            }
            else
            {
                ReadAndClose(entry.OpenEntryStream());
            }

            var header = entry.Parts.Cast<ZipFilePart>().Single().Header;
            var provider = (PpmdCompressingProvider)
                archive.Volumes.Single().GetProviders(header).GetProvider(CompressionType.PPMd)!;
            var dictionary = provider.DecoderCache!.Take((int)Allocator.HeapOffset + (16 << 20));
            Assert.NotNull(dictionary);
            dictionaries.Add(dictionary);
            provider.DecoderCache.Return(dictionary);
        }
        Assert.Equal(2, dictionaries.Count);
        Assert.Same(dictionaries[0], dictionaries[1]);
    }

    private static byte[] CreateData(int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, Size).Select(_ => (byte)random.Next('a', 'g')).ToArray();
    }

    private static byte[] CreateZip(bool zip64, bool descriptor)
    {
        using var output = new MemoryStream();
        Stream target = descriptor ? new ForwardOnlyStream(output) : output;
        var options = new ZipWriterOptions(CompressionType.PPMd)
        {
            LeaveStreamOpen = true,
            UseZip64 = zip64,
        };
        using (var writer = new ZipWriter(target, options))
        {
            writer.Write("0", new MemoryStream(CreateData(0)), modificationTime: null);
            writer.Write("1", new MemoryStream(CreateData(1)), modificationTime: null);
        }
        return output.ToArray();
    }

    private static byte[] ReadAndClose(Stream stream)
    {
        using (stream)
        {
            using var output = new MemoryStream();
            stream.CopyTo(output);
            return output.ToArray();
        }
    }

    private static async Task<byte[]> ReadAndCloseAsync(Stream stream)
    {
        await using var scope = stream.DisposeAsyncScope();
        using var output = new MemoryStream();
        await stream.CopyToAsync(output, 4096, TestContext.Current.CancellationToken);
        return output.ToArray();
    }

    private sealed class CountingProvider : CompressionProviderBase
    {
        private readonly PpmdCompressingProvider _inner = new();

        public List<CountingStream> Decoders { get; } = [];

        public override CompressionType CompressionType => CompressionType.PPMd;
        public override bool SupportsCompression => false;
        public override bool SupportsDecompression => true;

        public override Stream CreateCompressStream(Stream destination, int compressionLevel) =>
            throw new NotSupportedException();

        public override Stream CreateDecompressStream(Stream source) =>
            _inner.CreateDecompressStream(source);

        public override Stream CreateDecompressStream(Stream source, CompressionContext context) =>
            Track(_inner.CreateDecompressStream(source, context));

        public override async ValueTask<Stream> CreateDecompressStreamAsync(
            Stream source,
            CompressionContext context,
            CancellationToken cancellationToken = default
        ) => Track(await _inner.CreateDecompressStreamAsync(source, context, cancellationToken));

        private CountingStream Track(Stream stream)
        {
            var decoder = new CountingStream(stream);
            Decoders.Add(decoder);
            return decoder;
        }
    }

    private sealed class CountingStream(Stream inner) : AsyncDisposableStream
    {
        public int DisposeCount { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) =>
            inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            DisposeCount++;
            inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
