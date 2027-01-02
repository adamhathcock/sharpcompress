#if !LEGACY_DOTNET
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Readers;
using SharpCompress.Writers.SevenZip;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipFolderParallelTests : TestBase
{
    private static readonly ReaderOptions Parallel = ReaderOptions.ForFilePath with
    {
        Password = "testpassword",
        EnableParallelism = true,
    };

    public static TheoryData<string, bool> Fixtures()
    {
        var data = new TheoryData<string, bool>();
        foreach (var path in Directory.GetFiles(TEST_ARCHIVES_PATH, "7Zip.*.7z"))
        {
            // The password of this archive is not known.
            if (Path.GetFileName(path) == "7Zip.encryptedFiles.7z")
            {
                continue;
            }
            data.Add(Path.GetFileName(path), false);
            data.Add(Path.GetFileName(path), true);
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
    public async Task WriteToDirectory_Parallel_DecodesFoldersAtTheSameTime(bool useAsync)
    {
        Assert.SkipWhen(Environment.ProcessorCount < 2, "Needs two processors.");
        var path = CreateArchive(("a", "1"), ("b", "2"));
        using var probe = new OverlapProbe(TimeSpan.FromSeconds(30));

        await ExtractAsync(path, Parallel with { Progress = probe }, useAsync);

        Assert.True(probe.Overlapped);
        Assert.Equal("1", File.ReadAllText(GetScratchPath("a")));
        Assert.Equal("2", File.ReadAllText(GetScratchPath("b")));
    }

    [Fact]
    public void WriteToDirectory_CallerFileStream_StaysOpen()
    {
        using var stream = File.OpenRead(CreateArchive(("a", "1"), ("b", "2")));

        using (
            var archive = SevenZipArchive.OpenArchive(
                stream,
                Parallel with
                {
                    LeaveStreamOpen = true,
                }
            )
        )
        {
            archive.WriteToDirectory(SCRATCH_FILES_PATH);
        }

        Assert.Equal(2, ReadTree(SCRATCH_FILES_PATH).Count);
        Assert.Equal(0, stream.Seek(0, SeekOrigin.Begin));
        Assert.Equal('7', stream.ReadByte());
    }

    [Fact]
    public void WriteToDirectory_MemoryStream_IsSequential()
    {
        using var stream = new MemoryStream(
            File.ReadAllBytes(CreateArchive(("a", "1"), ("b", "2")))
        );

        AssertSequential(options => SevenZipArchive.OpenArchive(stream, options));
    }

    [Fact]
    public void WriteToDirectory_SplitArchive_IsSequential()
    {
        var bytes = File.ReadAllBytes(CreateArchive(("a", "1"), ("b", "2")));
        File.WriteAllBytes(GetScratch2Path("a.001"), bytes[..40]);
        File.WriteAllBytes(GetScratch2Path("a.002"), bytes[40..]);
        FileInfo[] parts = [new(GetScratch2Path("a.001")), new(GetScratch2Path("a.002"))];

        AssertSequential(options => SevenZipArchive.OpenArchive(parts, options));
    }

    [Theory]
    [InlineData("same")]
    [InlineData("SAME")]
    public void WriteToDirectory_SameDestination_IsSequential(string last)
    {
        var path = CreateArchive(("same", "first"), ("other", "other"), (last, "last"));

        AssertSequential(options => SevenZipArchive.OpenArchive(path, options));

        Assert.Equal("last", File.ReadAllText(GetScratchPath(last)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteToDirectory_LargeFoldersWithBlocks_MatchesSource(bool useAsync)
    {
        // The small dictionary makes the encoder start independent blocks in each folder.
        var contents = new[] { 7, 11 }
            .Select(period =>
                Enumerable.Range(0, 10_000_000).Select(i => (byte)(i % period)).ToArray()
            )
            .ToArray();
        var path = GetScratch2Path("archive.7z");
        using (var stream = File.Create(path))
        using (
            var writer = new SevenZipWriter(
                stream,
                new SevenZipWriterOptions
                {
                    LzmaProperties = new LzmaEncoderProperties(false, 1 << 20, 32),
                }
            )
        )
        {
            writer.Write("0", new MemoryStream(contents[0]), null);
            writer.Write("1", new MemoryStream(contents[1]), null);
        }

        await ExtractAsync(path, Parallel, useAsync);

        Assert.True(contents[0].AsSpan().SequenceEqual(File.ReadAllBytes(GetScratchPath("0"))));
        Assert.True(contents[1].AsSpan().SequenceEqual(File.ReadAllBytes(GetScratchPath("1"))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteToDirectory_DamagedFolders_ReportsTheOriginalError(bool useAsync)
    {
        var path = CreateArchive(("bad0", "damaged0"), ("good", "good"), ("bad1", "damaged1"));
        var bytes = File.ReadAllBytes(path);
        bytes[bytes.AsSpan().IndexOf("damaged0"u8)] ^= 1;
        bytes[bytes.AsSpan().IndexOf("damaged1"u8)] ^= 1;
        File.WriteAllBytes(path, bytes);

        var exception = await Assert.ThrowsAsync<InvalidFormatException>(() =>
            ExtractAsync(path, Parallel, useAsync)
        );

        if (!useAsync)
        {
            // Async extraction can cancel the first folder when the last one fails before it.
            Assert.Contains("bad0", exception.Message);
        }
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

        Assert.Equal(20, reports.Count);
        Assert.Equal(20, reports.Select(report => report.EntryPath).Distinct().Count());
        Assert.Equal(
            reports.Select(report => report.BytesTransferred).Order(),
            reports.Select(report => report.BytesTransferred)
        );
        Assert.Equal(210, reports[^1].BytesTransferred);
        Assert.All(reports, report => Assert.Equal(210, report.TotalBytes));
    }

    [Fact]
    public async Task WriteToDirectoryAsync_CancelledDuringExtraction_Stops()
    {
        var path = CreateArchive(Enumerable.Range(0, 500).Select(i => ($"{i}", "x")).ToArray());
        using var cancellation = new CancellationTokenSource();
        await using var archive = await SevenZipArchive.OpenAsyncArchive(path, Parallel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await archive.WriteToDirectoryAsync(
                SCRATCH_FILES_PATH,
                progress: new CallbackProgress(_ => cancellation.Cancel()),
                cancellationToken: cancellation.Token
            )
        );

        Assert.True(ReadTree(SCRATCH_FILES_PATH).Count < 500);
    }

    private void AssertSequential(Func<ReaderOptions, IArchive> open)
    {
        using var probe = new OverlapProbe(TimeSpan.FromMilliseconds(500));
        using var archive = open(Parallel with { Progress = probe });

        archive.WriteToDirectory(SCRATCH_FILES_PATH);

        Assert.True(probe.Used);
        Assert.False(probe.Overlapped);
    }

    // The writer puts each file in its own folder.
    private string CreateArchive(params (string Key, string Content)[] entries)
    {
        var path = GetScratch2Path("archive.7z");
        using var stream = File.Create(path);
        using var writer = new SevenZipWriter(stream, new SevenZipWriterOptions());
        foreach (var (key, content) in entries)
        {
            writer.Write(key, new MemoryStream(Encoding.UTF8.GetBytes(content)), null);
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

    // Holds the first file that is copied until another one is copied. This times out if the
    // files are extracted one after the other.
    private sealed class OverlapProbe(TimeSpan timeout) : IProgress<ProgressReport>, IDisposable
    {
        private readonly ManualResetEventSlim _second = new();
        private string? _firstPath;

        public bool Used => _firstPath is not null;
        public bool Overlapped { get; private set; }

        public void Report(ProgressReport value)
        {
            var firstPath = Interlocked.CompareExchange(ref _firstPath, value.EntryPath, null);
            if (firstPath is null)
            {
                Overlapped = _second.Wait(timeout);
            }
            else if (firstPath != value.EntryPath)
            {
                _second.Set();
            }
        }

        public void Dispose() => _second.Dispose();
    }
}
#endif
