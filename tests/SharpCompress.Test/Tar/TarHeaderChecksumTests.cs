using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Readers;
using SharpCompress.Readers.Tar;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

// A non-zero header block with a bad checksum is damage, not the end of the archive (#297).
public class TarHeaderChecksumTests
{
    // Each entry is shorter than one block, so headers sit at 0, 1024 and 2048.
    private const int SecondHeaderOffset = 1024;

    private static readonly string[] Names = ["first.txt", "second.txt", "third.txt"];

    [Theory]
    [InlineData("none", false, false)]
    [InlineData("none", false, true)]
    [InlineData("none", true, false)]
    [InlineData("none", true, true)]
    [InlineData("gz", false, false)]
    [InlineData("gz", false, true)]
    [InlineData("gz", true, false)]
    [InlineData("gz", true, true)]
    [InlineData("bz2", false, false)]
    [InlineData("bz2", false, true)]
    public async Task Reader_Throws_On_Corrupt_Second_Header(
        string compression,
        bool shortReads,
        bool useAsync
    )
    {
        var archive = Compress(CorruptSecondHeader(CreateTar(endBlocks: true)), compression);

        using var stream = OpenForwardOnly(archive, shortReads);
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(stream, disposeStream: false),
                ReaderOptions.ForExternalStream,
                token
            );
            Assert.True(await reader.MoveToNextEntryAsync(token));
            Assert.Equal("first.txt", reader.Entry.Key);
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
                await reader.MoveToNextEntryAsync(token)
            );
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(stream, ReaderOptions.ForExternalStream);
            Assert.True(reader.MoveToNextEntry());
            Assert.Equal("first.txt", reader.Entry.Key);
            Assert.Throws<IncompleteArchiveException>(() => reader.MoveToNextEntry());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TarReader_Throws_On_Corrupt_Second_Header(bool useAsync)
    {
        var archive = CorruptSecondHeader(CreateTar(endBlocks: true));

        using var stream = new ForwardOnlyStream(new MemoryStream(archive));
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = await TarReader.OpenAsyncReader(
                new AsyncOnlyStream(stream, disposeStream: false),
                ReaderOptions.ForExternalStream,
                token
            );
            Assert.True(await reader.MoveToNextEntryAsync(token));
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
                await reader.MoveToNextEntryAsync(token)
            );
        }
        else
        {
            using var reader = TarReader.OpenReader(stream, ReaderOptions.ForExternalStream);
            Assert.True(reader.MoveToNextEntry());
            Assert.Throws<IncompleteArchiveException>(() => reader.MoveToNextEntry());
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Archive_Throws_On_Corrupt_Second_Header(bool useFactory, bool useAsync)
    {
        var archive = CorruptSecondHeader(CreateTar(endBlocks: true));

        using var stream = new MemoryStream(archive);
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var tarArchive = useFactory
                ? await ArchiveFactory.OpenAsyncArchive(
                    stream,
                    ReaderOptions.ForExternalStream,
                    token
                )
                : await TarArchive.OpenAsyncArchive(stream, ReaderOptions.ForExternalStream, token);
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
            {
                await foreach (var _ in tarArchive.EntriesAsync.WithCancellation(token)) { }
            });
        }
        else
        {
            using var tarArchive = useFactory
                ? ArchiveFactory.OpenArchive(stream, ReaderOptions.ForExternalStream)
                : TarArchive.OpenArchive(stream, ReaderOptions.ForExternalStream);
            Assert.Throws<IncompleteArchiveException>(() =>
            {
                foreach (var _ in tarArchive.Entries) { }
            });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TarReader_Throws_On_Corrupt_First_Header(bool useAsync)
    {
        // TarReader.OpenReader falls back to an uncompressed reader without a valid first
        // header, so the first MoveToNextEntry used to return false as for an empty archive.
        var archive = CreateTar(endBlocks: true);
        archive[1] ^= 0x01;

        using var stream = new ForwardOnlyStream(new MemoryStream(archive));
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = await TarReader.OpenAsyncReader(
                new AsyncOnlyStream(stream, disposeStream: false),
                ReaderOptions.ForExternalStream,
                token
            );
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
                await reader.MoveToNextEntryAsync(token)
            );
        }
        else
        {
            using var reader = TarReader.OpenReader(stream, ReaderOptions.ForExternalStream);
            Assert.Throws<IncompleteArchiveException>(() => reader.MoveToNextEntry());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IsTarFile_Is_False_For_Corrupt_First_Header(bool useAsync)
    {
        var archive = CreateTar(endBlocks: true);
        archive[1] ^= 0x01;

        using var stream = new MemoryStream(archive);
        var isTar = useAsync
            ? await TarArchive.IsTarFileAsync(stream, TestContext.Current.CancellationToken)
            : TarArchive.IsTarFile(stream);

        Assert.False(isTar);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Reader_Throws_On_Junk_After_Last_Entry_Without_End_Blocks(
        bool shortReads,
        bool useAsync
    )
    {
        // Without a zero block, a damaged header and trailing junk look the same.
        var archive = Concat(CreateTar(endBlocks: false), CreateJunk());

        using var stream = OpenForwardOnly(archive, shortReads);
        var read = new List<string>();
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(stream, disposeStream: false),
                ReaderOptions.ForExternalStream,
                token
            );
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
            {
                while (await reader.MoveToNextEntryAsync(token))
                {
                    read.Add(reader.Entry.Key!);
                }
            });
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(stream, ReaderOptions.ForExternalStream);
            Assert.Throws<IncompleteArchiveException>(() =>
            {
                while (reader.MoveToNextEntry())
                {
                    read.Add(reader.Entry.Key!);
                }
            });
        }

        Assert.Equal(Names, read);
    }

    public static IEnumerable<object[]> IntactArchives()
    {
        foreach (var useAsync in new[] { false, true })
        {
            foreach (var shortReads in new[] { false, true })
            {
                // Two zero end blocks, as written by TarWriter.
                yield return ["end-blocks", shortReads, useAsync];
                // No end blocks: the archive ends at EOF after the last entry (#1564).
                yield return ["eof", shortReads, useAsync];
                // A zero block ends the archive; anything after it is not read.
                yield return ["zero-block-then-junk", shortReads, useAsync];
            }
        }
    }

    [Theory]
    [MemberData(nameof(IntactArchives))]
    public async Task Reader_Reads_All_Entries_Of_Intact_Archive(
        string layout,
        bool shortReads,
        bool useAsync
    )
    {
        var archive = CreateIntactArchive(layout);

        using var stream = OpenForwardOnly(archive, shortReads);
        var read = new List<string>();
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(stream, disposeStream: false),
                ReaderOptions.ForExternalStream,
                token
            );
            while (await reader.MoveToNextEntryAsync(token))
            {
                read.Add(reader.Entry.Key!);
            }
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(stream, ReaderOptions.ForExternalStream);
            while (reader.MoveToNextEntry())
            {
                read.Add(reader.Entry.Key!);
            }
        }

        Assert.Equal(Names, read);
    }

    [Theory]
    [InlineData("end-blocks", false)]
    [InlineData("end-blocks", true)]
    [InlineData("eof", false)]
    [InlineData("eof", true)]
    [InlineData("zero-block-then-junk", false)]
    [InlineData("zero-block-then-junk", true)]
    public async Task Archive_Reads_All_Entries_Of_Intact_Archive(string layout, bool useAsync)
    {
        var archive = CreateIntactArchive(layout);

        using var stream = new MemoryStream(archive);
        var read = new List<string>();
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var tarArchive = await TarArchive.OpenAsyncArchive(
                stream,
                ReaderOptions.ForExternalStream,
                token
            );
            await foreach (var entry in tarArchive.EntriesAsync.WithCancellation(token))
            {
                read.Add(entry.Key!);
            }
        }
        else
        {
            using var tarArchive = TarArchive.OpenArchive(stream, ReaderOptions.ForExternalStream);
            foreach (var entry in tarArchive.Entries)
            {
                read.Add(entry.Key!);
            }
        }

        Assert.Equal(Names, read);
    }

    private static byte[] CreateIntactArchive(string layout) =>
        layout switch
        {
            "end-blocks" => CreateTar(endBlocks: true),
            "eof" => CreateTar(endBlocks: false),
            "zero-block-then-junk" => Concat(
                CreateTar(endBlocks: false),
                new byte[TarHeaderBlockSize],
                CreateJunk()
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(layout)),
        };

    private const int TarHeaderBlockSize = 512;

    private static byte[] CreateTar(bool endBlocks)
    {
        using var output = new MemoryStream();
        using (
            var writer = new TarWriter(
                output,
                new TarWriterOptions(CompressionType.None, finalizeArchiveOnClose: endBlocks)
                {
                    LeaveStreamOpen = true,
                }
            )
        )
        {
            foreach (var name in Names)
            {
                using var content = new MemoryStream(Encoding.ASCII.GetBytes("content of " + name));
                writer.Write(name, content, new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            }
        }
        return output.ToArray();
    }

    private static byte[] CorruptSecondHeader(byte[] tar)
    {
        Assert.Equal((byte)'s', tar[SecondHeaderOffset]);
        // Flip one bit of the entry name; the stored checksum no longer matches.
        tar[SecondHeaderOffset + 1] ^= 0x01;
        return tar;
    }

    // Padding that is not all zeros. The checksum field is empty, so it reads as 0
    // and fails the check instead of failing to parse.
    private static byte[] CreateJunk()
    {
        var junk = new byte[TarHeaderBlockSize];
        var text = Encoding.ASCII.GetBytes("not a tar header");
        Array.Copy(text, junk, text.Length);
        return junk;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        using var output = new MemoryStream();
        foreach (var part in parts)
        {
            output.Write(part, 0, part.Length);
        }
        return output.ToArray();
    }

    private static Stream OpenForwardOnly(byte[] archive, bool shortReads) =>
        shortReads
            ? new ShortReadStream(new MemoryStream(archive), seekable: false)
            : new ForwardOnlyStream(new MemoryStream(archive));

    private static byte[] Compress(byte[] tar, string compression)
    {
        if (compression == "none")
        {
            return tar;
        }

        using var output = new MemoryStream();
        using (
            Stream compressor =
                compression == "gz"
                    ? new GZipStream(output, CompressionMode.Compress)
                    : BZip2Stream.Create(
                        output,
                        CompressionMode.Compress,
                        decompressConcatenated: false,
                        leaveOpen: true
                    )
        )
        {
            compressor.Write(tar, 0, tar.Length);
        }
        return output.ToArray();
    }
}
