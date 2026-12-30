using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.SevenZip;

// The reader from ExtractAllEntriesAsync must decode folders with async reads only.
// Every input below allows async reads only, one byte at a time.
public class SevenZipAsyncReaderTests : TestBase
{
    public static TheoryData<string, string?> Archives =>
        new()
        {
            { "7Zip.LZMA.7z", null },
            { "7Zip.LZMA2.7z", null },
            { "7Zip.BCJ.7z", null },
            { "7Zip.PPMd.7z", null },
            { "7Zip.delta.7z", null },
            { "7Zip.BZip2.7z", null },
            { "7Zip.ZSTD.7z", null },
            { "7Zip.Copy.7z", null },
            { "7Zip.solid.Deflate.7z", null },
            { "7Zip.solid.7z", null },
            { "7Zip.nonsolid.7z", null },
            { "7Zip.EmptyStream.7z", null },
            { "7Zip.LZMA.Aes.7z", "testpassword" },
            { "7Zip.LZMA2.Aes.7z", "testpassword" },
        };

    [Theory]
    [MemberData(nameof(Archives))]
    public async Task Async_Reader_Matches_Sync_Reader(string name, string? password)
    {
        var expected = ReadWithSyncReader(name, password);

        using var stream = OpenTestArchive(name);
        using var shortRead = new ShortReadStream(stream);
        using var asyncStream = new AsyncOnlyStream(shortRead, disposeStream: false);
        await using var archive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            CreateOptions(password),
            CancellationToken.None
        );
        await using var reader = await archive.ExtractAllEntriesAsync();

        var index = 0;
        while (await reader.MoveToNextEntryAsync(CancellationToken.None))
        {
            Assert.True(index < expected.Count);
            Assert.Equal(expected[index].Key, reader.Entry.Key);
            using var output = new MemoryStream();
            if (!reader.Entry.IsDirectory)
            {
                await using var input = await reader.OpenEntryStreamAsync(CancellationToken.None);
                await input.CopyToAsync(output, 81920, CancellationToken.None);
            }
            Assert.Equal(expected[index].Data, output.ToArray());
            index++;
        }
        Assert.Equal(expected.Count, index);
    }

    // WriteToDirectoryAsync extracts every 7z archive through the async reader.
    [Theory]
    [InlineData("7Zip.LZMA.7z")]
    [InlineData("7Zip.PPMd.7z")]
    [InlineData("7Zip.BZip2.7z")]
    public async Task WriteToDirectoryAsync_Matches_Original_Files(string name)
    {
        using var stream = OpenTestArchive(name);
        using var shortRead = new ShortReadStream(stream);
        using var asyncStream = new AsyncOnlyStream(shortRead, disposeStream: false);
        await using var archive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            CreateOptions(null),
            CancellationToken.None
        );

        await archive.WriteToDirectoryAsync(SCRATCH_FILES_PATH);

        VerifyFiles();
    }

    // Entries are skipped, written whole, or read in part and then disposed, so the reader
    // has to drain the decoder asynchronously before it moves to the next entry.
    [Theory]
    [InlineData("7Zip.LZMA.7z")]
    [InlineData("7Zip.PPMd.7z")]
    [InlineData("7Zip.solid.7z")]
    [InlineData("7Zip.nonsolid.7z")]
    public async Task Async_Reader_Skips_And_Drains_Entries(string name)
    {
        var expected = ReadWithSyncReader(name, null);

        using var stream = OpenTestArchive(name);
        using var shortRead = new ShortReadStream(stream);
        using var asyncStream = new AsyncOnlyStream(shortRead, disposeStream: false);
        await using var archive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            CreateOptions(null),
            CancellationToken.None
        );
        await using var reader = await archive.ExtractAllEntriesAsync();

        var index = 0;
        var written = 0;
        while (await reader.MoveToNextEntryAsync(CancellationToken.None))
        {
            Assert.Equal(expected[index].Key, reader.Entry.Key);
            if (!reader.Entry.IsDirectory)
            {
                switch (index % 3)
                {
                    case 1:
                    {
                        using var output = new MemoryStream();
                        await reader.WriteEntryToAsync(output, CancellationToken.None);
                        Assert.Equal(expected[index].Data, output.ToArray());
                        written++;
                        break;
                    }
                    case 2:
                    {
                        var prefix = new byte[Math.Min(10, expected[index].Data.Length)];
                        await using var input = await reader.OpenEntryStreamAsync(
                            CancellationToken.None
                        );
                        var read = 0;
                        while (read < prefix.Length)
                        {
                            var count = await input.ReadAsync(
                                prefix,
                                read,
                                prefix.Length - read,
                                CancellationToken.None
                            );
                            Assert.True(count > 0);
                            read += count;
                        }
                        Assert.Equal(
                            expected[index].Data.AsSpan(0, prefix.Length).ToArray(),
                            prefix
                        );
                        break;
                    }
                }
            }
            index++;
        }
        Assert.Equal(expected.Count, index);
        Assert.True(written > 0);
    }

    private static List<(string Key, byte[] Data)> ReadWithSyncReader(string name, string? password)
    {
        using var stream = OpenTestArchive(name);
        using var archive = ArchiveFactory.OpenArchive(stream, CreateOptions(password));
        using var reader = archive.ExtractAllEntries();
        var entries = new List<(string Key, byte[] Data)>();
        while (reader.MoveToNextEntry())
        {
            using var output = new MemoryStream();
            if (!reader.Entry.IsDirectory)
            {
                reader.WriteEntryTo(output);
            }
            entries.Add((reader.Entry.Key!, output.ToArray()));
        }
        return entries;
    }

    private static MemoryStream OpenTestArchive(string name) =>
        new(File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, name)));

    private static ReaderOptions CreateOptions(string? password) =>
        ReaderOptions.ForExternalStream.WithPassword(password);
}
