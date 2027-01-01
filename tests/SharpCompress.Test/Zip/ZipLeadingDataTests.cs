using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

// A self-extracting archive, or a zip appended to an executable with `copy /b` or `cat`, keeps
// the offsets the zip was written with, so every one is short by the length of the data in front.
public class ZipLeadingDataTests
{
    private static readonly string[] Names = { "a.txt", "dir/b.txt", "dir/c.bin" };

    // Each fixture stores outer.txt and inner.zip (containing inside.txt) without compression.
    [Theory]
    [InlineData("Rar.StoredZip.rar", false)]
    [InlineData("Rar.StoredZip.rar", true)]
    [InlineData("7Zip.StoredZip.7z", false)]
    [InlineData("7Zip.StoredZip.7z", true)]
    [InlineData("Tar.StoredZip.tar", false)]
    [InlineData("Tar.StoredZip.tar", true)]
    public async Task Detection_Prefers_Outer_Archive_To_Stored_Zip(string file, bool async)
    {
        var bytes = File.ReadAllBytes(Path.Combine(TestBase.TEST_ARCHIVES_PATH, file));
        var expected = new[] { "inner.zip", "outer.txt" };
        if (async)
        {
            await using var archive = await ArchiveFactory.OpenAsyncArchive(
                new MemoryStream(bytes)
            );
            Assert.Equal(
                expected,
                (await archive.EntriesAsync.ToListAsync()).Select(e => e.Key).OrderBy(k => k)
            );
            Assert.False(await ZipArchive.IsZipFileAsync(new MemoryStream(bytes)));
            if (archive.Type == ArchiveType.SevenZip)
            {
                await Assert.ThrowsAsync<InvalidFormatException>(async () =>
                    await ReaderFactory.OpenAsyncReader(new MemoryStream(bytes))
                );
            }
            else
            {
                await using var reader = await ReaderFactory.OpenAsyncReader(
                    new MemoryStream(bytes)
                );
                Assert.Equal(archive.Type, reader.Type);
                Assert.True(await reader.MoveToNextEntryAsync());
            }
        }
        else
        {
            using var archive = ArchiveFactory.OpenArchive(new MemoryStream(bytes));
            Assert.Equal(expected, archive.Entries.Select(e => e.Key).OrderBy(k => k));
            Assert.False(ZipArchive.IsZipFile(new MemoryStream(bytes)));
            if (archive.Type == ArchiveType.SevenZip)
            {
                Assert.Throws<InvalidFormatException>(() =>
                    ReaderFactory.OpenReader(new MemoryStream(bytes))
                );
            }
            else
            {
                using var reader = ReaderFactory.OpenReader(new MemoryStream(bytes));
                Assert.Equal(archive.Type, reader.Type);
                Assert.True(reader.MoveToNextEntry());
            }
        }
    }

    [Theory]
    [InlineData("Rar.StoredZip.rar")]
    [InlineData("7Zip.StoredZip.7z")]
    public async Task LookForHeader_Ignores_Archives_Inside_Prefixed_Zip(string file)
    {
        using var output = new MemoryStream();
        using (var writer = new ZipWriter(output, new ZipWriterOptions(CompressionType.None)))
        using (var input = File.OpenRead(Path.Combine(TestBase.TEST_ARCHIVES_PATH, file)))
        {
            writer.Write(file, input);
        }
        var bytes = Prefix(256, output.ToArray());
        var options = new ReaderOptions { LookForHeader = true };
        using var archive = ArchiveFactory.OpenArchive(new MemoryStream(bytes), options);
        Assert.Equal(ArchiveType.Zip, archive.Type);
        await using var asyncArchive = await ArchiveFactory.OpenAsyncArchive(
            new MemoryStream(bytes),
            options
        );
        Assert.Equal(ArchiveType.Zip, asyncArchive.Type);
    }

    [Theory]
    [InlineData("Rar.StoredZip.rar", ArchiveType.Rar)]
    [InlineData("7Zip.StoredZip.7z", ArchiveType.SevenZip)]
    public async Task LookForHeader_Finds_Outer_Archive_Before_Stored_Zip(
        string file,
        ArchiveType type
    )
    {
        var bytes = Prefix(256, File.ReadAllBytes(Path.Combine(TestBase.TEST_ARCHIVES_PATH, file)));
        var options = new ReaderOptions { LookForHeader = true };
        using var archive = ArchiveFactory.OpenArchive(new MemoryStream(bytes), options);
        Assert.Equal(type, archive.Type);
        await using var asyncArchive = await ArchiveFactory.OpenAsyncArchive(
            new MemoryStream(bytes),
            options
        );
        Assert.Equal(type, asyncArchive.Type);
    }

    [Theory]
    [InlineData(false, CompressionType.Deflate)]
    [InlineData(true, CompressionType.Deflate)]
    [InlineData(false, CompressionType.None)]
    [InlineData(true, CompressionType.None)]
    public async Task Archive_After_Leading_Data_Reads_All_Entries(
        bool async,
        CompressionType compressionType
    )
    {
        var zip = CreateZip(new ZipWriterOptions(compressionType), Names);
        var entries = await ReadEntries(Prefix(4096, zip), async);

        Assert.Equal(Names, entries.Keys);
        foreach (var name in Names)
        {
            Assert.Equal(Content(name), entries[name]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArchiveFactory_Detects_Zip_After_Leading_Data(bool async)
    {
        var bytes = Prefix(4096, CreateZip(new ZipWriterOptions(CompressionType.Deflate), Names));
        if (async)
        {
            await using var archive = await ArchiveFactory.OpenAsyncArchive(
                new MemoryStream(bytes),
                ReaderOptions.ForExternalStream
            );
            Assert.IsType<ZipArchive>(archive);
            Assert.Equal(Names, (await archive.EntriesAsync.ToListAsync()).Select(e => e.Key));
        }
        else
        {
            using var archive = ArchiveFactory.OpenArchive(
                new MemoryStream(bytes),
                ReaderOptions.ForExternalStream
            );
            Assert.IsType<ZipArchive>(archive);
            Assert.Equal(Names, archive.Entries.Select(e => e.Key));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IsZipFile_Agrees_With_ArchiveFactory_For_Zip_After_Leading_Data(bool async)
    {
        var bytes = Prefix(4096, CreateZip(new ZipWriterOptions(CompressionType.Deflate), Names));

        // Same data the factory opens as a ZipArchive.
        using (var archive = ArchiveFactory.OpenArchive(new MemoryStream(bytes)))
        {
            Assert.IsType<ZipArchive>(archive);
        }

        if (async)
        {
            await using var asyncOnly = new AsyncOnlyStream(new MemoryStream(bytes));
            Assert.True(await ZipArchive.IsZipFileAsync(asyncOnly));
            using var shortRead = new ShortReadStream(new MemoryStream(bytes));
            Assert.True(await ZipArchive.IsZipFileAsync(shortRead));
        }
        else
        {
            Assert.True(ZipArchive.IsZipFile(new MemoryStream(bytes)));
            using var shortRead = new ShortReadStream(new MemoryStream(bytes));
            Assert.True(ZipArchive.IsZipFile(shortRead));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IsZipFile_Is_False_For_Data_That_Is_Not_A_Zip(bool async)
    {
        var bytes = new byte[8192];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(i * 31);
        }

        if (async)
        {
            Assert.False(await ZipArchive.IsZipFileAsync(new MemoryStream(bytes)));
        }
        else
        {
            Assert.False(ZipArchive.IsZipFile(new MemoryStream(bytes)));
        }
    }

    [Fact]
    public void IsZipFile_Accepts_Leading_Data_From_A_File()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".exe");
        try
        {
            File.WriteAllBytes(
                path,
                Prefix(4096, CreateZip(new ZipWriterOptions(CompressionType.Deflate), Names))
            );
            Assert.True(ZipArchive.IsZipFile(path));
            Assert.True(ZipArchive.IsZipFile(new FileInfo(path)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zip64_Archive_After_Leading_Data_Reads_All_Entries(bool async)
    {
        // More than 65535 entries makes the writer add the Zip64 end records.
        var names = Enumerable.Range(0, ushort.MaxValue + 2).Select(i => $"f{i}").ToArray();
        var zip = CreateZip(new ZipWriterOptions(CompressionType.None), names);
        var entries = await ReadEntries(Prefix(1000, zip), async);

        Assert.Equal(names.Length, entries.Count);
        Assert.Equal(Content(names[^1]), entries[names[^1]]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_Archive_After_Leading_Data_Has_No_Entries(bool async)
    {
        var zip = CreateZip(new ZipWriterOptions(CompressionType.Deflate), Array.Empty<string>());
        Assert.Empty(await ReadEntries(Prefix(4096, zip), async));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Archive_With_Adjusted_Offsets_Is_Read_Unchanged(bool async)
    {
        // The leading data is part of the archive when the offsets already account for it, as
        // after `zip -A`; the gap between the directory and the end record is then not a shift.
        var zip = CreateZip(new ZipWriterOptions(CompressionType.Deflate), Names);
        var shifted = Prefix(512, zip);
        var gap = new byte[64];
        var withGap = new byte[shifted.Length + gap.Length];
        var eocd = shifted.Length - 22;
        shifted.AsSpan(0, eocd).CopyTo(withGap);
        gap.CopyTo(withGap, eocd);
        shifted.AsSpan(eocd).CopyTo(withGap.AsSpan(eocd + gap.Length));
        // Point the end record at where the directory now is.
        var offset = BitConverter.ToUInt32(withGap, withGap.Length - 6);
        BitConverter.GetBytes(offset + 512).CopyTo(withGap, withGap.Length - 6);
        AdjustLocalOffsets(withGap, 512);

        var entries = await ReadEntries(withGap, async);
        Assert.Equal(Names, entries.Keys);
        Assert.Equal(Content(Names[1]), entries[Names[1]]);
    }

    private static void AdjustLocalOffsets(byte[] zip, uint shift)
    {
        for (var i = 0; i + 46 <= zip.Length; i++)
        {
            if (BitConverter.ToUInt32(zip, i) == 0x02014b50)
            {
                var offset = BitConverter.ToUInt32(zip, i + 42);
                BitConverter.GetBytes(offset + shift).CopyTo(zip, i + 42);
            }
        }
    }

    private static byte[] Content(string name) => Encoding.UTF8.GetBytes($"content of {name}\n");

    private static byte[] Prefix(int length, byte[] zip)
    {
        var bytes = new byte[length + zip.Length];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        for (var i = 2; i < length; i++)
        {
            bytes[i] = (byte)(i * 31);
        }
        zip.CopyTo(bytes, length);
        return bytes;
    }

    private static byte[] CreateZip(ZipWriterOptions options, IEnumerable<string> names)
    {
        using var output = new MemoryStream();
        using (var writer = new ZipWriter(output, options))
        {
            foreach (var name in names)
            {
                writer.Write(
                    name,
                    new MemoryStream(Content(name)),
                    new DateTime(2020, 1, 2, 3, 4, 6)
                );
            }
        }
        return output.ToArray();
    }

    private static async Task<Dictionary<string, byte[]>> ReadEntries(byte[] bytes, bool async)
    {
        var result = new Dictionary<string, byte[]>();
        if (async)
        {
            await using var archive = await ZipArchive.OpenAsyncArchive(
                new MemoryStream(bytes),
                ReaderOptions.ForExternalStream
            );
            await foreach (var entry in archive.EntriesAsync)
            {
                using var output = new MemoryStream();
                using (var stream = await entry.OpenEntryStreamAsync())
                {
                    await stream.CopyToAsync(output);
                }
                result.Add(entry.Key!, output.ToArray());
            }
        }
        else
        {
            using var archive = ZipArchive.OpenArchive(
                new MemoryStream(bytes),
                ReaderOptions.ForExternalStream
            );
            foreach (var entry in archive.Entries)
            {
                using var output = new MemoryStream();
                using (var stream = entry.OpenEntryStream())
                {
                    stream.CopyTo(output);
                }
                result.Add(entry.Key!, output.ToArray());
            }
        }
        return result;
    }
}
