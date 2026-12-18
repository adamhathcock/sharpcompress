using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using SharpCompress.Archives;
using SharpCompress.Archives.Tar;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Writers.Zip;

namespace SharpCompress.Performance.Benchmarks;

[MemoryDiagnoser]
public class WritableAddBenchmarks
{
    [Params(1, 16, 128, 512, 2048)]
    public int Count { get; set; }

    [Params(false, true)]
    public bool Paused { get; set; }

    [Params('/', '\\')]
    public char Separator { get; set; }

    private string[] names = null!;

    [GlobalSetup]
    public void Setup() =>
        names = Enumerable.Range(0, Count).Select(i => $"dir{Separator}file{i:D5}.txt").ToArray();

    [Benchmark]
    public int Zip() => Add(ZipArchive.CreateArchive());

    [Benchmark]
    public int Tar() => Add(TarArchive.CreateArchive());

    [Benchmark]
    public async Task<int> ZipAsync() => await AddAsync(await ZipArchive.CreateAsyncArchive());

    [Benchmark]
    public async Task<int> TarAsync() => await AddAsync(await TarArchive.CreateAsyncArchive());

    private int Add(IWritableArchive archive)
    {
        using (archive)
        {
            using (Paused ? archive.PauseEntryRebuilding() : null)
            {
                foreach (var name in names)
                {
                    archive.AddEntry(name, Stream.Null, false);
                }
            }
            return archive.Entries.Count();
        }
    }

    private async Task<int> AddAsync(IWritableAsyncArchive archive)
    {
        await using (archive)
        {
            using (Paused ? archive.PauseEntryRebuilding() : null)
            {
                foreach (var name in names)
                {
                    await archive.AddEntryAsync(name, Stream.Null, false);
                }
            }
            // Materialize the deferred rebuild too. A new archive has no source I/O.
            return ((IArchive)archive).Entries.Count();
        }
    }
}

[MemoryDiagnoser]
public class StoredWriterBenchmarks
{
    private readonly ZipWriterOptions options = new(CompressionType.None)
    {
        LeaveStreamOpen = true,
    };
    private readonly ZipWriterEntryOptions entryOptions = new()
    {
        ModificationDateTime = new DateTime(2020, 1, 1),
    };
    private string[] names = null!;
    private byte[] destination = null!;

    [Params(1, 16, 128, 512, 2048)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        names = Enumerable.Range(0, Count).Select(i => $"dir/file{i:D5}.txt").ToArray();
        destination = new byte[Count * 256 + 128];
    }

    [Benchmark]
    public long Write()
    {
        using var output = new MemoryStream(destination);
        using (var writer = new ZipWriter(output, options))
        {
            foreach (var name in names)
            {
                using var entry = writer.WriteToStream(name, entryOptions);
            }
        }
        return output.Position;
    }
}

[MemoryDiagnoser]
public class SourceByteBenchmarks : IDisposable
{
    private const int Size = 65536;
    private readonly byte[] scratch = new byte[1];
    private SourceStream source = null!;

    [GlobalSetup]
    public void Setup()
    {
        source = new SourceStream(new MemoryStream(new byte[Size]), _ => null, new ReaderOptions());
        source.ReadByte();
    }

    [Benchmark]
    public int ReadByte()
    {
        source.Position = 0;
        var sum = 0;
        for (var i = 0; i < Size; i++)
        {
            sum += source.ReadByte();
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    public int ReuseArray()
    {
        source.Position = 0;
        var sum = 0;
        for (var i = 0; i < Size; i++)
        {
            source.Read(scratch, 0, 1);
            sum += scratch[0];
        }
        return sum;
    }

    [GlobalCleanup]
    public void Dispose()
    {
        source?.Dispose();
        GC.SuppressFinalize(this);
    }
}

[MemoryDiagnoser]
public class ZipCodecBenchmarks : ArchiveBenchmarkBase
{
    [Params("shrink", "reduce1", "reduce1-only", "implode", "ppmd", "deflate", "deflate64")]
    public string Codec { get; set; } = null!;
    private byte[] data = null!;
    private bool reduceOnly;

    // Zip.reduce1.zip also has a Shrink entry whose dictionary dominates allocations.
    private bool Include(IEntry entry) =>
        !entry.IsDirectory && (!reduceOnly || entry.CompressionType == CompressionType.Reduce1);

    [GlobalSetup]
    public void Setup()
    {
        reduceOnly = Codec == "reduce1-only";
        data = File.ReadAllBytes(
            GetArchivePath(reduceOnly ? "Zip.reduce1.zip" : $"Zip.{Codec}.zip")
        );
        using var input = new ProbeStream(data);
        using var archive = ZipArchive.OpenArchive(input);
        using var output = new MemoryStream();
        foreach (var entry in archive.Entries)
        {
            if (Include(entry))
            {
                using var source = entry.OpenEntryStream();
                var start = (int)output.Position;
                source.CopyTo(output);
                var digest = System.Security.Cryptography.SHA256.HashData(
                    output.GetBuffer().AsSpan(start, (int)output.Position - start)
                );
                Console.WriteLine($"{entry.Key}: {entry.Size} {Convert.ToHexString(digest)}");
            }
        }
        Console.WriteLine(
            $"{Codec}: {input.Calls} reads, {input.Singles} single, {input.Requested} requested, {input.Fetched} fetched, {output.Length} decoded"
        );
        if (output.Length != (reduceOnly ? 85428 : 100926))
        {
            throw new InvalidDataException(Codec);
        }
    }

    private sealed class ProbeStream(byte[] data) : MemoryStream(data)
    {
        public long Calls,
            Singles,
            Requested,
            Fetched;

        public override int Read(byte[] buffer, int offset, int count)
        {
            Calls++;
            Requested += count;
            if (count == 1)
            {
                Singles++;
            }
            var read = base.Read(buffer, offset, count);
            Fetched += read;
            return read;
        }
    }

    [Benchmark]
    public void Extract()
    {
        using var input = new MemoryStream(data);
        using var archive = ZipArchive.OpenArchive(input);
        foreach (var entry in archive.Entries)
        {
            if (Include(entry))
            {
                using var source = entry.OpenEntryStream();
                source.CopyTo(Stream.Null);
            }
        }
    }

    [Benchmark]
    public async Task ExtractAsync()
    {
        using var input = new MemoryStream(data);
        await using var archive = await ZipArchive.OpenAsyncArchive(input);
        await foreach (var entry in archive.EntriesAsync)
        {
            if (Include(entry))
            {
                await using var source = await entry.OpenEntryStreamAsync();
                await source.CopyToAsync(Stream.Null);
            }
        }
    }
}
