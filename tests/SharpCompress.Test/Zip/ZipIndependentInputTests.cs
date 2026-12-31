#if !LEGACY_DOTNET
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Zip;

// Most ZIP decoders do not dispose their input, so the entry stream must return its buffer.
[Collection(SharedArrayPoolCollection.Name)]
public class ZipIndependentInputTests : TestBase
{
    private static readonly ReaderOptions Parallel = ReaderOptions.ForFilePath with
    {
        Password = "test",
        EnableParallelism = true,
    };

    [Theory]
    [InlineData("Zip.none.zip")]
    [InlineData("Zip.none.datadescriptors.zip")]
    [InlineData("Zip.deflate.zip")]
    [InlineData("Zip.deflate.dd.zip")]
    [InlineData("Zip.deflate64.zip")]
    [InlineData("Zip.bzip2.zip")]
    [InlineData("Zip.bzip2.pkware.zip")]
    [InlineData("Zip.lzma.zip")]
    [InlineData("Zip.ppmd.zip")]
    [InlineData("Zip.shrink.zip")]
    [InlineData("Zip.reduce1.zip")]
    [InlineData("Zip.implode.zip")]
    [InlineData("Zip.deflate.WinzipAES.zip")]
    [InlineData("WinZip27_XZ.zipx")]
    [InlineData("WinZip27_ZSTD.zipx")]
    public async Task ClosingAnEntry_ReturnsTheInputBuffer(string name)
    {
        var token = TestContext.Current.CancellationToken;
        using var archive = ZipArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, name),
            Parallel
        );
        foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory).ToList())
        {
            foreach (var length in new[] { 1, int.MaxValue })
            {
                using (var recorder = new SharedArrayPoolRecorder())
                {
                    using (var stream = entry.OpenEntryStream())
                    {
                        Read(stream, length);
                    }
                    recorder.AssertAllReturned();
                }

                using (var recorder = new SharedArrayPoolRecorder())
                {
                    await using (var stream = await entry.OpenEntryStreamAsync(token))
                    {
                        await ReadAsync(stream, length, token);
                    }
                    recorder.AssertAllReturned();
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOpen_ReturnsTheInputBuffer(bool useAsync)
    {
        var path = GetScratchPath("damaged.zip");
        var bytes = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.zip"));
        // Damage the signature of the first local header.
        bytes[0] = 0;
        File.WriteAllBytes(path, bytes);
        using var archive = ZipArchive.OpenArchive(path, Parallel);
        var entry = archive
            .Entries.OfType<ZipArchiveEntry>()
            .Single(entry => entry.DirectoryEntryHeader!.RelativeOffsetOfEntryHeader == 0);

        using var recorder = new SharedArrayPoolRecorder();
        await Assert.ThrowsAsync<ArchiveOperationException>(async () =>
        {
            using var stream = useAsync
                ? await entry.OpenEntryStreamAsync(TestContext.Current.CancellationToken)
                : entry.OpenEntryStream();
        });

        recorder.AssertAllReturned();
    }

    [Fact]
    public async Task CancelledRead_ReturnsTheInputBuffer()
    {
        using var archive = ZipArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "Zip.ppmd.zip"),
            Parallel
        );
        var entry = archive.Entries.First(entry => !entry.IsDirectory);
        using var cancellation = new CancellationTokenSource();

        using var recorder = new SharedArrayPoolRecorder();
        await using (var stream = await entry.OpenEntryStreamAsync(cancellation.Token))
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await stream.ReadAsync(new byte[100], cancellation.Token)
            );
        }

        recorder.AssertAllReturned();
    }

    private static void Read(Stream stream, int length)
    {
        var buffer = new byte[1000];
        int read;
        while (length > 0 && (read = stream.Read(buffer, 0, Math.Min(length, buffer.Length))) > 0)
        {
            length -= read;
        }
    }

    private static async Task ReadAsync(Stream stream, int length, CancellationToken token)
    {
        var buffer = new byte[1000];
        int read;
        while (
            length > 0
            && (read = await stream.ReadAsync(buffer, 0, Math.Min(length, buffer.Length), token))
                > 0
        )
        {
            length -= read;
        }
    }
}
#endif
