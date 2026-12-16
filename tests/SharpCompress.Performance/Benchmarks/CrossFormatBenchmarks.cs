using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Readers;

namespace SharpCompress.Performance.Benchmarks;

[MemoryDiagnoser]
public class CrossFormatScanBenchmarks : ArchiveBenchmarkBase
{
    public static IEnumerable<string> Fixtures =>
        CrossFormatBenchmarks.Fixtures.Where(name =>
            !name.StartsWith("Tar.tar.", StringComparison.Ordinal)
        );

    [ParamsSource(nameof(Fixtures))]
    public string Fixture { get; set; } = null!;
    private byte[] data = null!;

    [GlobalSetup]
    public void Setup() => data = File.ReadAllBytes(GetArchivePath(Fixture));

    [Benchmark]
    public int Scan()
    {
        using var input = new MemoryStream(data);
        using var archive = ArchiveFactory.OpenArchive(input);
        return archive.Entries.Sum(entry => entry.Key?.Length ?? 0);
    }
}

[MemoryDiagnoser]
public class CrossFormatBenchmarks : ArchiveBenchmarkBase
{
    public static IEnumerable<string> Fixtures =>
        [
            "7Zip.Copy.7z",
            "7Zip.LZMA.7z",
            "7Zip.LZMA2.7z",
            "7Zip.BZip2.7z",
            "7Zip.PPMd.7z",
            "7Zip.ZSTD.7z",
            "Rar.none.rar",
            "Rar.rar",
            "Rar.solid.rar",
            "Rar5.none.rar",
            "Rar5.rar",
            "Rar5.solid.rar",
            "Tar.tar",
            "Tar.tar.gz",
            "Tar.tar.bz2",
            "Tar.tar.xz",
            "Tar.tar.lz",
            "Tar.tar.zst",
            "Tar.tar.Z",
            "Zip.deflate.zip",
            "Zip.bzip2.zip",
            "Zip.lzma.zip",
        ];

    [ParamsSource(nameof(Fixtures))]
    public string Fixture { get; set; } = null!;
    private byte[] data = null!;
    private bool sevenZip;

    [GlobalSetup]
    public async Task Setup()
    {
        data = File.ReadAllBytes(GetArchivePath(Fixture));
        sevenZip = Fixture.EndsWith(".7z", StringComparison.Ordinal);
        var original = Path.Combine(GetArchivePath(".."), "Original");
        var expected = new[] { "тест.txt", "exe/test.exe", "jpg/test.jpg" }
            .Select(name =>
                Convert.ToHexString(
                    SHA256.HashData(File.ReadAllBytes(Path.Combine(original, name)))
                )
            )
            .Order()
            .ToArray();
        var sync = new List<(string? Key, string Hash)>();
        var asyncEntries = new List<(string? Key, string Hash)>();
        Extract(sync);
        await ExtractAsync(asyncEntries);
        if (
            !sync.SequenceEqual(asyncEntries)
            || !sync.Select(e => e.Hash).Order().SequenceEqual(expected)
        )
        {
            throw new InvalidDataException($"Unexpected contents or entry order: {Fixture}");
        }
    }

    [Benchmark]
    public void Sequential() => Extract(null);

    [Benchmark]
    public Task SequentialAsync() => ExtractAsync(null);

    private void Extract(List<(string?, string)>? entries)
    {
        using var input = new MemoryStream(data);
        using var archive = sevenZip ? SevenZipArchive.OpenArchive(input) : null;
        using var reader = archive?.ExtractAllEntries() ?? ReaderFactory.OpenReader(input);
        while (reader.MoveToNextEntry())
        {
            if (!reader.Entry.IsDirectory)
            {
                using var output = entries is null ? null : new MemoryStream();
                reader.WriteEntryTo(output ?? Stream.Null);
                entries?.Add(
                    (reader.Entry.Key, Convert.ToHexString(SHA256.HashData(output!.ToArray())))
                );
            }
        }
    }

    private async Task ExtractAsync(List<(string?, string)>? entries)
    {
        using var input = new MemoryStream(data);
        await using var archive = sevenZip ? await SevenZipArchive.OpenAsyncArchive(input) : null;
        await using var reader = archive is null
            ? await ReaderFactory.OpenAsyncReader(input)
            : await archive.ExtractAllEntriesAsync();
        while (await reader.MoveToNextEntryAsync())
        {
            if (!reader.Entry.IsDirectory)
            {
                using var output = entries is null ? null : new MemoryStream();
                await reader.WriteEntryToAsync(output ?? Stream.Null);
                entries?.Add(
                    (reader.Entry.Key, Convert.ToHexString(SHA256.HashData(output!.ToArray())))
                );
            }
        }
    }
}
