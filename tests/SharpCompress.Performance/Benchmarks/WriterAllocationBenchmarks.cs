using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Writers.Zip;

namespace SharpCompress.Performance.Benchmarks;

[MemoryDiagnoser]
public class DeflateSetupBenchmarks
{
    [Params(0, 128, 1024, 65536, -65536)]
    public int Size { get; set; }

    private readonly ZipWriterOptions stored = new(CompressionType.None);
    private readonly ZipWriterOptions deflate = new(CompressionType.Deflate);
    private readonly ZipWriterEntryOptions options = new()
    {
        ModificationDateTime = new DateTime(2020, 1, 1),
    };
    private byte[] data = null!;
    private byte[] output = null!;
    private string[] names = null!;

    [GlobalSetup]
    public void Setup()
    {
        data = new byte[Math.Abs(Size)];
        if (Size < 0)
        {
            new Random(42).NextBytes(data);
        }
        names = Enumerable
            .Range(0, Size is > 1024 or < 0 ? 4 : 256)
            .Select(i => $"dir/file{i:D5}.txt")
            .ToArray();
        output = new byte[(data.Length + 512) * names.Length];
        foreach (var run in new Func<long>[] { Raw, GZip, Zip, Stored })
        {
            var length = (int)run();
            Console.WriteLine(
                $"{run.Method.Name} {Size}: {length} bytes {Convert.ToHexString(SHA256.HashData(output.AsSpan(0, length)))}"
            );
        }
    }

    [Benchmark]
    public long Raw() => Compress(false);

    [Benchmark]
    public long GZip() => Compress(true);

    private long Compress(bool gzip)
    {
        using var destination = new MemoryStream(output);
        foreach (var _ in names)
        {
            using Stream encoder = gzip
                ? new GZipStream(
                    destination,
                    CompressionMode.Compress,
                    CompressionLevel.Default,
                    System.Text.Encoding.UTF8,
                    true
                )
                {
                    LastModified = options.ModificationDateTime,
                }
                : new DeflateStream(
                    destination,
                    CompressionMode.Compress,
                    CompressionLevel.Default,
                    true
                );
            encoder.Write(data, 0, data.Length);
        }
        return destination.Position;
    }

    [Benchmark]
    public long Zip() => Write(deflate);

    [Benchmark]
    public long Stored() => Write(stored);

    private long Write(ZipWriterOptions settings)
    {
        using var destination = new MemoryStream(output);
        using (var writer = new ZipWriter(destination, settings))
        {
            foreach (var name in names)
            {
                using var entry = writer.WriteToStream(name, options);
                entry.Write(data, 0, data.Length);
            }
        }
        return destination.Position;
    }
}

[MemoryDiagnoser]
public class ZipMetadataBenchmarks
{
    // Forward-only ZIP64 puts sizes in central extra fields even for small entries.
    private sealed class ForwardOutput : MemoryStream
    {
        public override bool CanSeek => false;
    }

    [Params(1, 2048, 65536)]
    public int Count { get; set; }

    [Params("Short", "Long", "Zip64Comment")]
    public string Shape { get; set; } = null!;

    private string[] names = null!;
    private byte[] archiveBytes = null!;
    private byte[] destination = null!;
    private readonly ZipWriterOptions settings = new(CompressionType.None);
    private readonly ZipWriterEntryOptions options = new()
    {
        ModificationDateTime = new DateTime(2020, 1, 1),
    };

    [GlobalSetup]
    public void Setup()
    {
        settings.UseZip64 = Shape == "Zip64Comment";
        options.EntryComment = settings.UseZip64 ? new string('c', 128) : string.Empty;
        names = Enumerable
            .Range(0, Count)
            .Select(i => $"{i:D8}".PadRight(Shape == "Short" ? 16 : 128, 'x'))
            .ToArray();
        using var buffer = settings.UseZip64 ? new ForwardOutput() : new MemoryStream();
        using (var writer = new ZipWriter(buffer, settings))
        {
            foreach (var name in names)
            {
                using var entry = writer.WriteToStream(name, options);
                entry.WriteByte(42);
            }
        }
        archiveBytes = buffer.ToArray();
        destination = new byte[archiveBytes.Length];
        Console.WriteLine($"{Shape} {Count}: {archiveBytes.Length} bytes");
    }

    [Benchmark]
    public int Scan()
    {
        using var stream = new MemoryStream(archiveBytes);
        using var archive = ZipArchive.OpenArchive(stream);
        return archive.Entries.Sum(e => e.Key!.Length);
    }

    [Benchmark]
    public async Task<int> ScanAsync()
    {
        using var stream = new MemoryStream(archiveBytes);
        await using var archive = await ZipArchive.OpenAsyncArchive(stream);
        var length = 0;
        await foreach (var entry in archive.EntriesAsync)
        {
            length += entry.Key!.Length;
        }
        return length;
    }

    [Benchmark]
    public void FirstOpen()
    {
        using var stream = new MemoryStream(archiveBytes);
        using var archive = ZipArchive.OpenArchive(stream);
        using var entry = archive.Entries.First().OpenEntryStream();
    }

    [Benchmark]
    public void Extract()
    {
        using var stream = new MemoryStream(archiveBytes);
        using var archive = ZipArchive.OpenArchive(stream);
        foreach (var entry in archive.Entries)
        {
            using var source = entry.OpenEntryStream();
            source.CopyTo(Stream.Null);
        }
    }

    [Benchmark]
    public async Task<long> WriteAsync()
    {
        using var stream = new MemoryStream(destination);
        await using (var writer = new ZipWriter(stream, settings))
        {
            foreach (var name in names)
            {
                await writer.WriteAsync(name, Stream.Null, options);
            }
        }
        return stream.Position;
    }
}
