using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using SharpCompress.Common;
using SharpCompress.Compressors.ArcLzw;
using SharpCompress.IO;
using SharpCompress.Providers;
using SharpCompress.Providers.Default;
using SharpCompress.Readers;

namespace SharpCompress.Performance.Benchmarks;

[MemoryDiagnoser]
public class MultipartSeekBenchmarks : IDisposable
{
    [Params(1, 8, 1024)]
    public int Parts { get; set; }
    private SourceStream source = null!;
    private readonly int[] positions = new int[1024];

    [GlobalSetup]
    public void Setup()
    {
        source = new SourceStream(
            new MemoryStream(new byte[256]),
            i => i < Parts ? new MemoryStream(new byte[256]) : null,
            new ReaderOptions()
        );
        source.LoadAllParts();
        var random = new Random(42);
        for (var i = 0; i < positions.Length; i++)
        {
            positions[i] = random.Next(Parts * 256);
        }
    }

    [Benchmark]
    public long Local()
    {
        var start = (Parts - 1) * 256;
        foreach (var pos in positions)
        {
            source.Position = start + 1 + pos % 255;
        }
        return source.Position;
    }

    [Benchmark]
    public long RandomAccess()
    {
        foreach (var pos in positions)
        {
            source.Position = pos;
        }
        return source.Position;
    }

    [GlobalCleanup]
    public void Dispose()
    {
        source?.Dispose();
        GC.SuppressFinalize(this);
    }
}

[MemoryDiagnoser]
public class ArcCrunchBenchmarks : ArchiveBenchmarkBase
{
    [Params(false, true)]
    public bool LongRuns { get; set; }

    private byte[] data = null!;
    private readonly byte[] output = new byte[8192];

    [GlobalSetup]
    public void Setup()
    {
        if (LongRuns)
        {
            // Eight nine-bit codes per group, ending with a dictionary reset.
            using var packed = new MemoryStream();
            packed.WriteByte(12);
            for (var i = 0; i < 2048; i++)
            {
                var bits = 0;
                var count = 0;
                foreach (var code in new[] { 65, 144, 255, 66, 144, 255, 67, 256 })
                {
                    bits |= code << count;
                    count += 9;
                    while (count >= 8)
                    {
                        packed.WriteByte((byte)bits);
                        bits >>= 8;
                        count -= 8;
                    }
                }
            }
            data = packed.ToArray();
        }
        else
        {
            var archive = File.ReadAllBytes(GetArchivePath("Arc.crunched.arc"));
            data = archive
                .AsSpan(29, BinaryPrimitives.ReadInt32LittleEndian(archive.AsSpan(15)))
                .ToArray();
        }
        using var stream = new ArcLzwStream(new MemoryStream(data), data.Length);
        Console.WriteLine(
            $"ARC: {data.Length} compressed, {Read()} decoded, {Convert.ToHexString(SHA256.HashData(stream))}"
        );
    }

    [Benchmark]
    public int Read()
    {
        using var input = new MemoryStream(data);
        using var stream = new ArcLzwStream(input, data.Length);
        int read,
            total = 0;
        while ((read = stream.Read(output, 0, output.Length)) != 0)
        {
            total += read;
        }
        return total;
    }
}

[MemoryDiagnoser]
public class TarDetectionBenchmarks : ArchiveBenchmarkBase
{
    [Params("tar.zst", "", "zip")]
    public string Hint { get; set; } = null!;
    private byte[] data = null!;
    private ReaderOptions options = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        data = File.ReadAllBytes(GetArchivePath("Tar.tar.zst"));
        options = ReaderOptions.ForExternalStream with { ExtensionHint = Hint };
        var provider = new CountingProvider();
        using var input = new CountingStream(data);
        await Extract(input, options with { Providers = options.Providers.With(provider) });
        Console.WriteLine(
            $"TAR '{Hint}': {input.Calls} calls, {input.Bytes} bytes, {provider.Starts} decoder starts"
        );
    }

    [Benchmark]
    public async Task ExtractAsync()
    {
        using var input = new MemoryStream(data);
        await Extract(input, options);
    }

    private static async Task Extract(Stream input, ReaderOptions options)
    {
        await using var reader = await ReaderFactory.OpenAsyncReader(input, options);
        while (await reader.MoveToNextEntryAsync())
        {
            if (!reader.Entry.IsDirectory)
            {
                await reader.WriteEntryToAsync(Stream.Null);
            }
        }
    }

    private sealed class CountingStream(byte[] data) : MemoryStream(data)
    {
        public int Calls,
            Bytes;

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = base.Read(buffer.Span);
            Calls++;
            Bytes += count;
            return new ValueTask<int>(count);
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        ) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private sealed class CountingProvider : CompressionProviderBase
    {
        private readonly ZStandardCompressionProvider inner = new();
        public int Starts;
        public override CompressionType CompressionType => CompressionType.ZStandard;
        public override bool SupportsCompression => false;
        public override bool SupportsDecompression => true;

        public override Stream CreateCompressStream(Stream destination, int compressionLevel) =>
            throw new NotSupportedException();

        public override Stream CreateDecompressStream(Stream source)
        {
            Starts++;
            return inner.CreateDecompressStream(source);
        }
    }
}
