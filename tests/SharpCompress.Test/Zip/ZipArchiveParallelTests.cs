#if !LEGACY_DOTNET
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Providers;
using SharpCompress.Providers.Default;
using SharpCompress.Readers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipArchiveParallelTests : TestBase
{
    private static readonly ReaderOptions Parallel = ReaderOptions.ForFilePath with
    {
        Password = "test",
        EnableParallelism = true,
    };

    public static TheoryData<string, bool> Fixtures()
    {
        var data = new TheoryData<string, bool>();
        foreach (
            var name in new[]
            {
                "Zip.none.zip",
                "Zip.none.datadescriptors.zip",
                "Zip.deflate.zip",
                "Zip.deflate.dd.zip",
                "Zip.deflate64.zip",
                "Zip.bzip2.zip",
                "Zip.bzip2.dd.zip",
                "Zip.bzip2.pkware.zip",
                "Zip.lzma.zip",
                "Zip.lzma.dd.zip",
                "Zip.ppmd.zip",
                "Zip.ppmd.dd.zip",
                "Zip.shrink.zip",
                "Zip.reduce1.zip",
                "Zip.reduce4.zip",
                "Zip.implode.zip",
                "Zip.zip64.zip",
                "Zip.deflate.WinzipAES.zip",
                "Zip.deflate.WinzipAES2.zip",
                "Zip.zstd.WinzipAES.mixed.zip",
                "Zip.many.aes256.datadescriptor.zip",
                "Zip.deflate.zipcrypto.datadescriptor.zip",
                "WinZip27_XZ.zipx",
                "WinZip27_ZSTD.zipx",
                // These use the sequential fallback.
                "Zip.deflate.split.001",
                "WinZip26.nocomp.multi.zip",
            }
        )
        {
            data.Add(name, false);
            data.Add(name, true);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task WriteToDirectory_Parallel_MatchesSequential(string name, bool useAsync)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, name);
        await ExtractAsync(path, Parallel with { EnableParallelism = false }, false);
        await ExtractAsync(path, Parallel, useAsync, SCRATCH2_FILES_PATH);

        var expected = ReadTree(SCRATCH_FILES_PATH);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, ReadTree(SCRATCH2_FILES_PATH));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteToDirectory_Parallel_DecodesEntriesAtTheSameTime(bool useAsync)
    {
        Assert.SkipWhen(Environment.ProcessorCount < 2, "Needs two processors.");
        var path = CreateArchive(("a", "1"), ("b", "2"));
        using var probe = new ProbeProvider(expectedOverlap: 2);

        await ExtractAsync(path, WithProbe(probe), useAsync);

        Assert.True(probe.Overlapped);
        Assert.Equal("1", File.ReadAllText(GetScratchPath("a")));
        Assert.Equal("2", File.ReadAllText(GetScratchPath("b")));
    }

    [Fact]
    public void WriteToDirectory_CallerFileStream_IsParallelAndStaysOpen()
    {
        Assert.SkipWhen(Environment.ProcessorCount < 2, "Needs two processors.");
        using var stream = File.OpenRead(CreateArchive(("a", "1"), ("b", "2")));
        using var probe = new ProbeProvider(expectedOverlap: 2);

        using (
            var archive = ZipArchive.OpenArchive(
                stream,
                WithProbe(probe) with
                {
                    LeaveStreamOpen = true,
                }
            )
        )
        {
            archive.WriteToDirectory(SCRATCH_FILES_PATH);
        }

        Assert.True(probe.Overlapped);
        Assert.Equal(0, stream.Seek(0, SeekOrigin.Begin));
        Assert.Equal('P', stream.ReadByte());
    }

    [Fact]
    public void WriteToDirectory_MemoryStream_IsSequential()
    {
        using var stream = new MemoryStream(
            File.ReadAllBytes(CreateArchive(("a", "1"), ("b", "2")))
        );
        AssertSequential(probe => ZipArchive.OpenArchive(stream, WithProbe(probe)));
    }

    [Fact]
    public void WriteToDirectory_AddedEntry_IsSequential()
    {
        var path = CreateArchive(("a", "1"), ("b", "2"));
        using var added = new MemoryStream();
        AssertSequential(probe =>
        {
            var archive = ZipArchive.OpenArchive(path, WithProbe(probe));
            archive.AddEntry("c", added, false);
            return archive;
        });
    }

    [Theory]
    [InlineData("same", "same")]
    [InlineData("same", "SAME")]
    public void WriteToDirectory_SameDestination_IsSequential(string first, string last)
    {
        var path = CreateArchive((first, "first"), ("other", "other"), (last, "last"));

        AssertSequential(probe => ZipArchive.OpenArchive(path, WithProbe(probe)));

        Assert.Equal("last", File.ReadAllText(GetScratchPath(last)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteToDirectory_DamagedEntries_ReportsTheOriginalError(bool useAsync)
    {
        var path = CreateArchive(
            CompressionType.None,
            ("bad0", "damaged0"),
            ("good", "good"),
            ("bad1", "damaged1")
        );
        var bytes = File.ReadAllBytes(path);
        bytes[bytes.AsSpan().IndexOf("damaged0"u8)] ^= 1;
        bytes[bytes.AsSpan().IndexOf("damaged1"u8)] ^= 1;
        File.WriteAllBytes(path, bytes);

        var exception = await Assert.ThrowsAsync<InvalidFormatException>(() =>
            ExtractAsync(path, Parallel, useAsync)
        );

        Assert.Contains("CRC mismatch", exception.Message);
        if (!useAsync)
        {
            // Async extraction can cancel the first entry when the last one fails before it.
            Assert.Contains("bad0", exception.Message);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteToDirectory_PathTraversal_WritesNothing(bool useAsync)
    {
        var path = CreateArchive(("a", "1"), ("zz/evil", "2"), ("b", "3"));
        var bytes = File.ReadAllBytes(path);
        for (int i; (i = bytes.AsSpan().IndexOf("zz/evil"u8)) >= 0; )
        {
            "../evil"u8.CopyTo(bytes.AsSpan(i));
        }
        File.WriteAllBytes(path, bytes);
        Directory.CreateDirectory(GetScratchPath("target"));

        await Assert.ThrowsAsync<ExtractionException>(() =>
            ExtractAsync(path, Parallel, useAsync, GetScratchPath("target"))
        );

        Assert.Empty(
            Directory.EnumerateFiles(SCRATCH_FILES_PATH, "*", SearchOption.AllDirectories)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteToDirectory_Parallel_SharesTheTotalLimit(bool useAsync)
    {
        var path = CreateArchive(
            Enumerable.Range(0, 50).Select(i => ($"{i}", new string('x', 1000))).ToArray()
        );
        var options = new ExtractionOptions { MaxTotalBytes = 49_999, BufferSize = 64 };

        var exception = await Assert.ThrowsAsync<ExtractionException>(() =>
            ExtractAsync(path, Parallel, useAsync, options: options)
        );
        Assert.Contains(nameof(ExtractionOptions.MaxTotalBytes), exception.Message);
        Assert.True(ReadTree(SCRATCH_FILES_PATH).Sum(file => file.Content.Length) < 50_000);

        CleanScratch();
        path = CreateArchive(
            Enumerable.Range(0, 50).Select(i => ($"{i}", new string('x', 1000))).ToArray()
        );
        await ExtractAsync(
            path,
            Parallel,
            useAsync,
            options: options with
            {
                MaxTotalBytes = 50_000,
                MaxEntryBytes = 1000,
            }
        );
        Assert.Equal(50_000, ReadTree(SCRATCH_FILES_PATH).Sum(file => file.Content.Length));

        exception = await Assert.ThrowsAsync<ExtractionException>(() =>
            ExtractAsync(
                path,
                Parallel,
                useAsync,
                options: new ExtractionOptions { MaxEntryBytes = 999 }
            )
        );
        Assert.Contains(nameof(ExtractionOptions.MaxEntryBytes), exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteToDirectory_Parallel_ReportsEachFileOnce(bool useAsync)
    {
        var path = CreateArchive(
            Enumerable.Range(0, 20).Select(i => ($"{i}", new string('x', i + 1))).ToArray()
        );
        var reports = new List<ProgressReport>();

        await ExtractAsync(
            path,
            Parallel,
            useAsync,
            progress: new CallbackProgress(report => reports.Add(report))
        );

        Assert.Equal(20, reports.Select(report => report.EntryPath).Distinct().Count());
        Assert.Equal(20, reports.Count);
        Assert.True(
            reports
                .Zip(reports.Skip(1))
                .All(pair => pair.First.BytesTransferred < pair.Second.BytesTransferred)
        );
        Assert.Equal(210, reports[^1].BytesTransferred);
        Assert.All(reports, report => Assert.Equal(210, report.TotalBytes));
    }

    [Fact]
    public async Task WriteToDirectoryAsync_CancelledDuringExtraction_Stops()
    {
        var path = CreateArchive(Enumerable.Range(0, 500).Select(i => ($"{i}", "x")).ToArray());
        using var cancellation = new CancellationTokenSource();
        await using var archive = await ZipArchive.OpenAsyncArchive(path, Parallel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await archive.WriteToDirectoryAsync(
                SCRATCH_FILES_PATH,
                progress: new CallbackProgress(_ => cancellation.Cancel()),
                cancellationToken: cancellation.Token
            )
        );

        Assert.True(ReadTree(SCRATCH_FILES_PATH).Count < 500);
    }

    [Fact]
    public void OpenEntryStream_TwoEntriesInterleaved_KeepSeparatePositions()
    {
        using var archive = ZipArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.zip"),
            Parallel
        );
        var entries = archive.Entries.Where(entry => !entry.IsDirectory).Take(2).ToArray();
        var expected = entries.Select(ReadAll).ToArray();

        using var first = entries[0].OpenEntryStream();
        using var second = entries[1].OpenEntryStream();
        var actual = new[] { new MemoryStream(), new MemoryStream() };
        var buffer = new byte[100];
        int firstRead;
        int secondRead;
        do
        {
            firstRead = first.Read(buffer, 0, buffer.Length);
            actual[0].Write(buffer, 0, firstRead);
            secondRead = second.Read(buffer, 0, buffer.Length);
            actual[1].Write(buffer, 0, secondRead);
        } while (firstRead + secondRead > 0);

        Assert.Equal(expected[0], actual[0].ToArray());
        Assert.Equal(expected[1], actual[1].ToArray());

        static byte[] ReadAll(IArchiveEntry entry)
        {
            using var output = new MemoryStream();
            entry.WriteTo(output);
            return output.ToArray();
        }
    }

    private void AssertSequential(Func<ProbeProvider, IArchive> open)
    {
        using var probe = new ProbeProvider(expectedOverlap: 1);
        using var archive = open(probe);
        archive.WriteToDirectory(SCRATCH_FILES_PATH);
        Assert.Equal([Environment.CurrentManagedThreadId], probe.Threads.Distinct());
        Assert.True(probe.Threads.Count >= 2);
    }

    private static ReaderOptions WithProbe(ProbeProvider probe) =>
        Parallel with
        {
            Providers = CompressionProviderRegistry.Default.With(probe),
        };

    private string CreateArchive(params (string Key, string Content)[] entries) =>
        CreateArchive(CompressionType.Deflate, entries);

    private string CreateArchive(
        CompressionType compressionType,
        params (string Key, string Content)[] entries
    )
    {
        var path = GetScratch2Path("archive.zip");
        using var stream = File.Create(path);
        using var writer = new ZipWriter(stream, new ZipWriterOptions(compressionType));
        foreach (var (key, content) in entries)
        {
            writer.Write(
                key,
                new MemoryStream(Encoding.UTF8.GetBytes(content)),
                new DateTime(2020, 1, 1)
            );
        }
        return path;
    }

    private async Task ExtractAsync(
        string path,
        ReaderOptions readerOptions,
        bool useAsync,
        string? destination = null,
        ExtractionOptions? options = null,
        IProgress<ProgressReport>? progress = null
    )
    {
        destination ??= SCRATCH_FILES_PATH;
        if (useAsync)
        {
            await using var archive = await ArchiveFactory.OpenAsyncArchive(path, readerOptions);
            await archive.WriteToDirectoryAsync(
                destination,
                options,
                progress,
                TestContext.Current.CancellationToken
            );
        }
        else
        {
            using var archive = ArchiveFactory.OpenArchive(path, readerOptions);
            archive.WriteToDirectory(destination, options, progress);
        }
    }

    private static List<(string Name, DateTime Modified, string Content)> ReadTree(string root) =>
        Directory
            .EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path =>
                Directory.Exists(path)
                    ? (Path.GetRelativePath(root, path) + "/", default, string.Empty)
                    : (
                        Path.GetRelativePath(root, path),
                        File.GetLastWriteTimeUtc(path),
                        Encoding.Latin1.GetString(File.ReadAllBytes(path))
                    )
            )
            .ToList();

    private sealed class CallbackProgress(Action<ProgressReport> callback)
        : IProgress<ProgressReport>
    {
        public void Report(ProgressReport value) => callback(value);
    }

    // Records the threads that open entries. Each open waits until the expected number of
    // entries is open, which cannot happen if the entries are extracted one after the other.
    private sealed class ProbeProvider(int expectedOverlap) : CompressionProviderBase, IDisposable
    {
        private readonly DeflateCompressionProvider _inner = new();
        private readonly CountdownEvent _open = new(expectedOverlap);

        public ConcurrentQueue<int> Threads { get; } = new();
        public bool Overlapped { get; private set; }

        public void Dispose() => _open.Dispose();

        public override CompressionType CompressionType => CompressionType.Deflate;
        public override bool SupportsCompression => false;
        public override bool SupportsDecompression => true;

        public override Stream CreateCompressStream(Stream destination, int compressionLevel) =>
            throw new NotSupportedException();

        public override Stream CreateDecompressStream(Stream source)
        {
            Threads.Enqueue(Environment.CurrentManagedThreadId);
            if (!_open.IsSet)
            {
                _open.Signal();
                Overlapped = _open.Wait(TimeSpan.FromSeconds(30));
            }
            return _inner.CreateDecompressStream(source);
        }
    }
}
#endif
