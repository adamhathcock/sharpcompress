using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.Detection;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test;

/// <summary>
/// Files that are compressed without an archive format around them: .bz2, .lz, .xz and .zst.
/// </summary>
public class SingleFileReaderTests : TestBase
{
    public SingleFileReaderTests() => UseExtensionInsteadOfNameToVerify = true;

    private static readonly byte[] Content = Encoding.ASCII.GetBytes("single file content\n");

    // The library can't write XZ. This is Content compressed with liblzma.
    private const string XzContent =
        "/Td6WFoAAATm1rRGAgAhARYAAAB0L+WjAQATc2luZ2xlIGZpbGUgY29udGVudAoAPOmOlTqKU54AASwU+AptAx+2830BAAAAAARZWg==";

    public static TheoryData<ArchiveType, CompressionType, string, bool> Formats
    {
        get
        {
            var formats = new TheoryData<ArchiveType, CompressionType, string, bool>();
            foreach (var useAsync in new[] { false, true })
            {
                formats.Add(ArchiveType.BZip2, CompressionType.BZip2, "bz2", useAsync);
                formats.Add(ArchiveType.LZip, CompressionType.LZip, "lz", useAsync);
                formats.Add(ArchiveType.Xz, CompressionType.Xz, "xz", useAsync);
                formats.Add(ArchiveType.ZStandard, CompressionType.ZStandard, "zst", useAsync);
            }
            return formats;
        }
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Reads_A_File_As_One_Entry(
        ArchiveType archiveType,
        CompressionType compressionType,
        string extension,
        bool useAsync
    )
    {
        var path = GetScratch2Path("sample.txt." + extension);
        File.WriteAllBytes(path, Compress(compressionType, Content));

        var result = await ReadAsync(path, ReaderOptions.ForFilePath, useAsync);

        Assert.Equal(archiveType, result.ArchiveType);
        Assert.Equal(compressionType, result.CompressionType);
        Assert.Equal("sample.txt", result.Key);
        Assert.Equal(Content, result.Data);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Reads_All_Concatenated_Streams_Of_A_Forward_Only_Stream(
        ArchiveType archiveType,
        CompressionType compressionType,
        string extension,
        bool useAsync
    )
    {
        var part = Compress(compressionType, Content);
        var options = ReaderOptions.ForExternalStream.WithExtensionHint(extension);

        foreach (var readerOptions in new[] { ReaderOptions.ForExternalStream, options })
        {
            using var input = new MemoryStream([.. part, .. part]);
            var result = await ReadAsync(new ForwardOnlyStream(input), readerOptions, useAsync);

            Assert.Equal(archiveType, result.ArchiveType);
            Assert.Equal("data", result.Key);
            Assert.Equal([.. Content, .. Content], result.Data);
        }
    }

    [Theory]
    [InlineData(CompressionType.BZip2, false)]
    [InlineData(CompressionType.BZip2, true)]
    [InlineData(CompressionType.LZip, false)]
    [InlineData(CompressionType.LZip, true)]
    [InlineData(CompressionType.ZStandard, false)]
    [InlineData(CompressionType.ZStandard, true)]
    public async Task Reads_Incompressible_Data_From_A_Forward_Only_Stream(
        CompressionType compressionType,
        bool useAsync
    )
    {
        // The first BZip2 block alone is larger than both 900 000 bytes and the rewind buffer.
        var content = new byte[1_000_000];
        new Random(1).NextBytes(content);
        using var input = new MemoryStream(Compress(compressionType, content));

        var result = await ReadAsync(
            new ForwardOnlyStream(input),
            ReaderOptions.ForExternalStream,
            useAsync
        );

        Assert.Equal(content, result.Data);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Extension_Hint_Keeps_Compressed_Tar(
        ArchiveType archiveType,
        CompressionType compressionType,
        string extension,
        bool useAsync
    )
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar." + extension);
        var options = ReaderOptions.ForFilePath.WithExtensionHint(extension);

        if (useAsync)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(path, options);
            Assert.Equal(ArchiveType.Tar, reader.Type);
            await reader.WriteAllToDirectoryAsync(SCRATCH_FILES_PATH);
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(path, options);
            Assert.Equal(ArchiveType.Tar, reader.Type);
            reader.WriteAllToDirectory(SCRATCH_FILES_PATH);
        }

        VerifyFiles();
        foreach (var hint in new[] { extension, "tar." + extension })
        {
            using var file = File.OpenRead(path);
            Assert.Equal(6, await CountEntriesAsync(new ForwardOnlyStream(file), hint, useAsync));
        }
        var detection = ArchiveDetector.DetectArchive(path).NotNull();
        Assert.NotEqual(archiveType, detection.ContainerType);
        Assert.Equal(compressionType, detection.OuterCompressionType);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Reports_Truncated_Data(
        ArchiveType archiveType,
        CompressionType compressionType,
        string extension,
        bool useAsync
    )
    {
        var compressed = Compress(compressionType, Content);
        var path = GetScratch2Path("sample." + extension);

        foreach (var length in new[] { 12, compressed.Length - 1 })
        {
            File.WriteAllBytes(path, compressed.Take(length).ToArray());

            var detection = useAsync
                ? await ArchiveDetector.DetectArchiveAsync(path)
                : ArchiveDetector.DetectArchive(path);
            Assert.Equal(archiveType, detection?.ContainerType);
            Assert.True(ArchiveDetector.IsArchive(path, out var type));
            Assert.Equal(archiveType, type);
            await Assert.ThrowsAnyAsync<Exception>(() =>
                ReadAsync(path, ReaderOptions.ForFilePath, useAsync)
            );
        }
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Is_Detected_As_A_Reader_Only_Format(
        ArchiveType archiveType,
        CompressionType compressionType,
        string extension,
        bool useAsync
    )
    {
        var path = GetScratch2Path("sample." + extension);
        File.WriteAllBytes(path, Compress(compressionType, Content));

        var (isArchive, type) = useAsync
            ? await ArchiveDetector.IsArchiveAsync(path)
            : (ArchiveDetector.IsArchive(path, out var syncType), syncType);
        var information = (
            useAsync
                ? await ArchiveInspector.InspectArchiveAsync(path)
                : ArchiveInspector.InspectArchive(path)
        ).NotNull();

        Assert.True(isArchive);
        Assert.Equal(archiveType, type);
        Assert.Equal(archiveType, information.Detection.ContainerType);
        Assert.Null(information.Detection.OuterCompressionType);
        Assert.Equal(ArchiveAccessMode.Reader, information.Detection.SupportedApis);
        Assert.Equal(ArchiveInformationStatus.Partial, information.Status);
        Assert.Equal(1, information.EntryCount);
        Assert.Equal(1, information.EntriesWithUnknownSizeCount);
        Assert.Null(information.UncompressedPayloadSize);
    }

    [Theory]
    [InlineData("sample.BZ2", "sample")]
    [InlineData("sample", "sample.out")]
    [InlineData(".bz2", "data")]
    public void Extracts_Beside_The_Source(string source, string expected)
    {
        var path = GetScratch2Path(source);
        var compressed = Compress(CompressionType.BZip2, Content);
        File.WriteAllBytes(path, compressed);

        using (var reader = ReaderFactory.OpenReader(path))
        {
            reader.WriteAllToDirectory(SCRATCH2_FILES_PATH);
        }

        Assert.Equal(compressed, File.ReadAllBytes(path));
        Assert.Equal(Content, File.ReadAllBytes(GetScratch2Path(expected)));
    }

    [Theory]
    [InlineData("BZ and then some text")]
    [InlineData("BZ-1 is a road")]
    [InlineData("BZh")]
    [InlineData("BZh0")]
    public async Task Text_That_Starts_With_BZ_Is_Not_BZip2(string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);

        Assert.False(BZip2Stream.IsBZip2(new MemoryStream(bytes)));
        Assert.False(await BZip2Stream.IsBZip2Async(new MemoryStream(bytes)));
        Assert.False(ArchiveDetector.IsArchive(new MemoryStream(bytes), out _));
    }

    private static async Task<int> CountEntriesAsync(Stream stream, string hint, bool useAsync)
    {
        var options = ReaderOptions.ForExternalStream.WithExtensionHint(hint);
        var count = 0;
        if (useAsync)
        {
            await using var asyncReader = await ReaderFactory.OpenAsyncReader(stream, options);
            while (await asyncReader.MoveToNextEntryAsync())
            {
                count++;
            }
            return count;
        }
        using var reader = ReaderFactory.OpenReader(stream, options);
        while (reader.MoveToNextEntry())
        {
            count++;
        }
        return count;
    }

    internal static byte[] Compress(CompressionType type, byte[] content)
    {
        if (type == CompressionType.Xz)
        {
            Assert.Same(Content, content);
            return Convert.FromBase64String(XzContent);
        }

        var output = new MemoryStream();
        using (
            Stream compressor = type switch
            {
                CompressionType.BZip2 => BZip2Stream.Create(
                    output,
                    CompressionMode.Compress,
                    false
                ),
                CompressionType.LZip => LZipStream.Create(output, CompressionMode.Compress),
                CompressionType.ZStandard => new CompressionStream(output),
                _ => throw new ArgumentOutOfRangeException(nameof(type)),
            }
        )
        {
            compressor.Write(content, 0, content.Length);
        }
        return output.ToArray();
    }

    private static async Task<Result> ReadAsync(string path, ReaderOptions options, bool useAsync)
    {
        if (useAsync)
        {
            await using var asyncReader = await ReaderFactory.OpenAsyncReader(path, options);
            return await ReadAsync(asyncReader);
        }
        using var reader = ReaderFactory.OpenReader(path, options);
        return Read(reader);
    }

    internal static async Task<Result> ReadAsync(
        Stream stream,
        ReaderOptions options,
        bool useAsync
    )
    {
        if (useAsync)
        {
            await using var asyncReader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(stream),
                options
            );
            return await ReadAsync(asyncReader);
        }
        using var reader = ReaderFactory.OpenReader(stream, options);
        return Read(reader);
    }

    private static Result Read(IReader reader)
    {
        using var output = new MemoryStream();
        Assert.True(reader.MoveToNextEntry());
        var entry = reader.Entry;
        reader.WriteEntryTo(output);
        Assert.False(reader.MoveToNextEntry());
        return new Result(reader.Type, entry.CompressionType, entry.Key, output.ToArray());
    }

    private static async Task<Result> ReadAsync(IAsyncReader reader)
    {
        using var output = new MemoryStream();
        Assert.True(await reader.MoveToNextEntryAsync());
        var entry = reader.Entry;
        await reader.WriteEntryToAsync(output);
        Assert.False(await reader.MoveToNextEntryAsync());
        return new Result(reader.Type, entry.CompressionType, entry.Key, output.ToArray());
    }

    internal sealed record Result(
        ArchiveType ArchiveType,
        CompressionType CompressionType,
        string? Key,
        byte[] Data
    );
}

[Collection(SharedArrayPoolCollection.Name)]
public class SingleFileReaderLifetimeTests
{
    [Theory]
    [InlineData(CompressionType.BZip2, false)]
    [InlineData(CompressionType.BZip2, true)]
    [InlineData(CompressionType.LZip, false)]
    [InlineData(CompressionType.LZip, true)]
    [InlineData(CompressionType.ZStandard, false)]
    [InlineData(CompressionType.ZStandard, true)]
    public async Task Releases_Buffers_And_Respects_LeaveStreamOpen(
        CompressionType compressionType,
        bool useAsync
    )
    {
        // More than the rewind buffer holds, so that the TAR probe hands over its own.
        var content = new byte[200_000];
        new Random(1).NextBytes(content);
        var compressed = SingleFileReaderTests.Compress(compressionType, content);

        foreach (var forwardOnly in new[] { false, true })
        {
            foreach (var leaveOpen in new[] { false, true })
            {
                var source = new MemoryStream(compressed);
                Stream input = forwardOnly ? new ForwardOnlyStream(source) : source;
                var options = new ReaderOptions { LeaveStreamOpen = leaveOpen };
                using var pool = new SharedArrayPoolRecorder();

                var result = await SingleFileReaderTests.ReadAsync(input, options, useAsync);

                Assert.Equal(content, result.Data);
                pool.AssertAllReturned();
                Assert.Equal(leaveOpen, input.CanRead);
            }
        }
    }
}
