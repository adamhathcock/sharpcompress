using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Readers;
using SharpCompress.Writers;

namespace SharpCompress.Performance.Benchmarks;

[MemoryDiagnoser]
public class AsyncFileBenchmarks : ArchiveBenchmarkBase
{
    private byte[] _writePayload = null!;
    private string _outputPath = null!;

    [GlobalSetup(Target = nameof(WriteZipAsync))]
    public void SetupWrite()
    {
        _writePayload = new byte[256 * 1024];
        new Random(42).NextBytes(_writePayload);
        _outputPath = Path.Combine(
            Path.GetTempPath(),
            $"SharpCompress.Performance-{Guid.NewGuid():N}.zip"
        );
    }

    [Benchmark]
    [Arguments("Zip.deflate.zip")]
    [Arguments("Zip.deflate64.zip")]
    [Arguments("Zip.bzip2.zip")]
    [Arguments("Zip.lzma.zip")]
    public async Task ExtractZipAsync(string fileName)
    {
        await using var input = OpenInput(fileName);
        await using var archive = await ZipArchive.OpenAsyncArchive(input).ConfigureAwait(false);
        await foreach (var entry in archive.EntriesAsync.ConfigureAwait(false))
        {
            if (!entry.IsDirectory)
            {
                await using var data = await entry.OpenEntryStreamAsync().ConfigureAwait(false);
                await data.CopyToAsync(Stream.Null, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    [Benchmark]
    [Arguments("7Zip.LZMA.7z")]
    [Arguments("7Zip.LZMA2.7z")]
    public async Task ExtractSevenZipAsync(string fileName)
    {
        await using var input = OpenInput(fileName);
        await using var archive = await SevenZipArchive
            .OpenAsyncArchive(input)
            .ConfigureAwait(false);
        await using var reader = await archive.ExtractAllEntriesAsync().ConfigureAwait(false);
        while (await reader.MoveToNextEntryAsync().ConfigureAwait(false))
        {
            if (!reader.Entry.IsDirectory)
            {
                await reader.WriteEntryToAsync(Stream.Null).ConfigureAwait(false);
            }
        }
    }

    [Benchmark]
    [Arguments("Tar.tar.xz")]
    [Arguments("Tar.tar.zst")]
    public async Task ExtractTarAsync(string fileName)
    {
        await using var input = OpenInput(fileName);
        await using var reader = await ReaderFactory.OpenAsyncReader(input).ConfigureAwait(false);
        while (await reader.MoveToNextEntryAsync().ConfigureAwait(false))
        {
            if (!reader.Entry.IsDirectory)
            {
                await reader.WriteEntryToAsync(Stream.Null).ConfigureAwait(false);
            }
        }
    }

    [Benchmark]
    [Arguments(CompressionType.BZip2)]
    [Arguments(CompressionType.ZStandard)]
    public async Task WriteZipAsync(CompressionType compression)
    {
        await using var output = new FileStream(
            _outputPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose
        );
        await using var writer = await WriterFactory
            .OpenAsyncWriter(
                output,
                ArchiveType.Zip,
                new WriterOptions(compression) { LeaveStreamOpen = true }
            )
            .ConfigureAwait(false);
        using var input = new MemoryStream(_writePayload, writable: false);
        await writer.WriteAsync("payload.bin", input).ConfigureAwait(false);
    }

    private static FileStream OpenInput(string fileName) =>
        new(
            GetArchivePath(fileName),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );
}
