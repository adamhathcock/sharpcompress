using System;
using System.IO;
using System.Linq;
using BenchmarkDotNet.Attributes;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;

namespace SharpCompress.Performance.Benchmarks;

[MemoryDiagnoser]
public class ImageArchiveReadBenchmarks
{
    private static string DirectoryPath =>
        Environment.GetEnvironmentVariable("SHARPCOMPRESS_IMAGES")!;
    private byte[] archiveBytes = null!;

    [ParamsSource(nameof(Archives))]
    public string Name { get; set; } = null!;

    public static string[] Archives() =>
        string.IsNullOrEmpty(DirectoryPath)
            ? ["disabled"]
            : Directory
                .GetFiles(DirectoryPath, "local-*.*")
                .Where(path => Path.GetExtension(path) is ".cbz" or ".cbr")
                .Select(path => Path.GetFileName(path)!)
                .Order(StringComparer.Ordinal)
                .ToArray();

    [GlobalSetup]
    public void SetupRead()
    {
        archiveBytes = File.ReadAllBytes(Path.Combine(DirectoryPath, Name));
        // External writers may silently store incompressible entries.
        var expected = Enum.Parse<CompressionType>(
            Path.GetFileNameWithoutExtension(Name)["local-".Length..]
        );
        using var input = new MemoryStream(archiveBytes);
        using var archive = ArchiveFactory.OpenArchive(input);
        if (
            archive.Entries.Count() != ImageFixtures.PageCount
            || archive.Entries.Any(entry => entry.CompressionType != expected)
        )
        {
            throw new InvalidDataException(
                $"Expected {ImageFixtures.PageCount} {expected} entries in {Name}."
            );
        }
    }

    [Benchmark]
    public void ReadArchive()
    {
        using var input = new MemoryStream(archiveBytes);
        using var archive = ArchiveFactory.OpenArchive(input);
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.OpenEntryStream();
            stream.CopyTo(Stream.Null);
        }
    }

    [Benchmark]
    public void ReadReader()
    {
        using var input = new MemoryStream(archiveBytes);
        using var reader = ReaderFactory.OpenReader(input);
        while (reader.MoveToNextEntry())
        {
            reader.WriteEntryTo(Stream.Null);
        }
    }
}

[MemoryDiagnoser]
public class ImageArchiveWriteBenchmarks
{
    public static CompressionType[] Methods { get; } =
    [
        CompressionType.None,
        CompressionType.Deflate,
        CompressionType.BZip2,
        CompressionType.LZMA,
        CompressionType.PPMd,
        CompressionType.ZStandard,
    ];

    private (string Name, byte[] Bytes)[] pages = null!;
    private byte[] buffer = null!;

    [GlobalSetup]
    public void SetupWrite()
    {
        var directory = Environment.GetEnvironmentVariable("SHARPCOMPRESS_IMAGES")!;
        pages = Enumerable
            .Range(1, ImageFixtures.PageCount)
            .Select(i => $"{i:000}.jpg")
            .Select(name => (name, File.ReadAllBytes(Path.Combine(directory, name))))
            .ToArray();
        buffer = new byte[pages.Sum(page => page.Bytes.Length) + 16 * 1024 * 1024];
    }

    [Benchmark]
    [ArgumentsSource(nameof(Methods))]
    public long Write(CompressionType method)
    {
        using var output = new MemoryStream(buffer);
        output.SetLength(0);
        using (
            var writer = new ZipWriter(
                output,
                new ZipWriterOptions(method) { LeaveStreamOpen = true }
            )
        )
        {
            foreach (var page in pages)
            {
                using var input = new MemoryStream(page.Bytes, writable: false);
                writer.Write(page.Name, input);
            }
        }
        return output.Length;
    }
}
