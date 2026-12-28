using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

// The end record declares a longer archive comment than the stream holds. The synchronous
// readers keep the bytes that are present, as Python's zipfile does, and so must the async ones.
public class ZipTruncatedArchiveCommentTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Archive_Reads_Entries_When_Archive_Comment_Is_Truncated(bool async)
    {
        var zip = TruncateComment(CreateZip());
        var entries = new Dictionary<string, string>();
        if (async)
        {
            await using var archive = await ArchiveFactory.OpenAsyncArchive(
                new MemoryStream(zip),
                ReaderOptions.ForExternalStream
            );
            await foreach (var entry in archive.EntriesAsync)
            {
                using var reader = new StreamReader(await entry.OpenEntryStreamAsync());
                entries.Add(entry.Key!, await reader.ReadToEndAsync());
            }
        }
        else
        {
            using var archive = ArchiveFactory.OpenArchive(
                new MemoryStream(zip),
                ReaderOptions.ForExternalStream
            );
            foreach (var entry in archive.Entries)
            {
                using var reader = new StreamReader(entry.OpenEntryStream());
                entries.Add(entry.Key!, reader.ReadToEnd());
            }
        }

        var single = Assert.Single(entries);
        Assert.Equal("a.txt", single.Key);
        Assert.Equal("hello", single.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reader_Reads_Entries_When_Archive_Comment_Is_Truncated(bool async)
    {
        var zip = TruncateComment(CreateZip());
        var entries = new Dictionary<string, string>();
        if (async)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new MemoryStream(zip),
                ReaderOptions.ForExternalStream
            );
            while (await reader.MoveToNextEntryAsync())
            {
                using var text = new StreamReader(await reader.OpenEntryStreamAsync());
                entries.Add(reader.Entry.Key!, await text.ReadToEndAsync());
            }
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(
                new MemoryStream(zip),
                ReaderOptions.ForExternalStream
            );
            while (reader.MoveToNextEntry())
            {
                using var text = new StreamReader(reader.OpenEntryStream());
                entries.Add(reader.Entry.Key!, text.ReadToEnd());
            }
        }

        var single = Assert.Single(entries);
        Assert.Equal("a.txt", single.Key);
        Assert.Equal("hello", single.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_Archive_With_Truncated_Comment_Is_Detected(bool async)
    {
        var zip = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(zip, 0x06054b50);
        zip = TruncateComment(zip);
        if (async)
        {
            await using var archive = await ArchiveFactory.OpenAsyncArchive(
                new MemoryStream(zip),
                ReaderOptions.ForExternalStream
            );
            Assert.Empty(await archive.EntriesAsync.ToListAsync());
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new MemoryStream(zip),
                ReaderOptions.ForExternalStream
            );
            Assert.False(await reader.MoveToNextEntryAsync());
        }
        else
        {
            using var archive = ArchiveFactory.OpenArchive(
                new MemoryStream(zip),
                ReaderOptions.ForExternalStream
            );
            Assert.Empty(archive.Entries);
            using var reader = ReaderFactory.OpenReader(
                new MemoryStream(zip),
                ReaderOptions.ForExternalStream
            );
            Assert.False(reader.MoveToNextEntry());
        }
    }

    private static byte[] CreateZip()
    {
        using var output = new MemoryStream();
        using (var writer = new ZipWriter(output, new ZipWriterOptions(CompressionType.Deflate)))
        {
            writer.Write(
                "a.txt",
                new MemoryStream(Encoding.ASCII.GetBytes("hello")),
                new DateTime(2020, 1, 2, 3, 4, 6)
            );
        }
        return output.ToArray();
    }

    // The comment length is the last field of an end record without a comment.
    private static byte[] TruncateComment(byte[] zip)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(zip.Length - 2), 10);
        return zip;
    }
}
