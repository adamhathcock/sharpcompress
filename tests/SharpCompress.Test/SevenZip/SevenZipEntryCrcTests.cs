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
using SharpCompress.Common.SevenZip;
using SharpCompress.Crypto;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.SevenZip;

// 7z entry streams check the stored CRC once the entry has been read to its end
// (ReaderOptions.CheckSevenZipCrc, on by default). Extraction must not check it again.
public class SevenZipEntryCrcTests : TestBase
{
    public enum ReadMethod
    {
        CopyTo,
        ReadByte,
        Span,
        Exact,
    }

    private static readonly string[] ValidArchiveNames =
    [
        "7Zip.Copy.7z",
        "7Zip.LZMA.7z",
        "7Zip.LZMA2.7z",
        "7Zip.PPMd.7z",
        "7Zip.BZip2.7z",
        "7Zip.solid.Deflate.7z",
        "7Zip.ZSTD.7z",
        "7Zip.BCJ.7z",
        "7Zip.BCJ2.7z",
        "7Zip.delta.7z",
        "7Zip.solid.7z",
        "7Zip.nonsolid.7z",
        "7Zip.EmptyStream.7z",
        "7Zip.LZMA.Aes.7z",
        "7Zip.LZMA2.Aes.7z",
    ];

    private static readonly ReadMethod[] ReadMethods =
    [
        ReadMethod.CopyTo,
        ReadMethod.ReadByte,
#if !LEGACY_DOTNET
        ReadMethod.Span,
#endif
        ReadMethod.Exact,
    ];

    public static TheoryData<string> ValidArchives => new(ValidArchiveNames);

    // The BCJ2 decoder reads its first input bytes synchronously, so AsyncOnlyStream rejects it.
    public static TheoryData<string> ValidAsyncArchives =>
        new(ValidArchiveNames.Where(name => name != "7Zip.BCJ2.7z"));

    public static TheoryData<string, ReadMethod> ValidArchiveReads
    {
        get
        {
            var data = new TheoryData<string, ReadMethod>();
            foreach (var name in ValidArchiveNames)
            {
                foreach (var method in ReadMethods)
                {
                    data.Add(name, method);
                }
            }
            return data;
        }
    }

    public static TheoryData<string> CorruptibleArchives =>
        new(
            "7Zip.Copy.7z",
            "7Zip.LZMA.7z",
            "7Zip.PPMd.7z",
            "7Zip.BZip2.7z",
            "7Zip.ZSTD.7z",
            "7Zip.solid.7z",
            "7Zip.nonsolid.7z",
            "7Zip.solid.Deflate.7z"
        );

    public static TheoryData<ReadMethod> AllReadMethods => new(ReadMethods);

    public static TheoryData<bool, bool> OptionMatrix =>
        new()
        {
            { true, true },
            { true, false },
            { false, true },
            { false, false },
        };

    [Fact]
    public void Option_Defaults_To_True()
    {
        Assert.True(new ReaderOptions().CheckSevenZipCrc);
        Assert.True(ReaderOptions.ForExternalStream.CheckSevenZipCrc);
        Assert.False(
            (ReaderOptions.ForFilePath with { CheckSevenZipCrc = false }).CheckSevenZipCrc
        );
    }

    [Theory]
    [InlineData("7Zip.EmptyStream.7z", true)]
    [InlineData("7Zip.LZMA.7z", true)]
    [InlineData("7Zip.LZMA.7z", false)]
    public void Only_Entries_With_Data_And_Crc_Are_Wrapped(string name, bool checkSevenZipCrc)
    {
        using var stream = OpenArchiveStream(name);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null, checkSevenZipCrc));
        var wrapped = 0;
        foreach (var entry in archive.Entries)
        {
            var header = ((SevenZipEntry)entry).FilePart.Header;
            using var input = entry.OpenEntryStream();
            var expected = checkSevenZipCrc && header.HasStream && header.Crc.HasValue;
            Assert.Equal(expected, input is SevenZipCrcStream);
            if (expected)
            {
                wrapped++;
            }
        }
        if (checkSevenZipCrc && name != "7Zip.EmptyStream.7z")
        {
            Assert.True(wrapped > 0);
        }
    }

    [Theory]
    [MemberData(nameof(ValidArchiveReads))]
    public void Archive_Valid_Entries_Read_Without_Error(string name, ReadMethod method)
    {
        var password = PasswordFor(name);
        var expected = ReadUnchecked(name, password);

        using var stream = OpenArchiveStream(name);
        using var shortRead = new ShortReadStream(stream);
        using var archive = SevenZipArchive.OpenArchive(shortRead, Options(password));
        foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
        {
            using var input = entry.OpenEntryStream();
            Assert.Equal(expected[entry.Key!], Read(input, method, entry.Size));
        }
    }

    [Theory]
    [MemberData(nameof(ValidAsyncArchives))]
    public async Task Archive_Valid_Entries_Read_Without_Error_Async(string name)
    {
        var password = PasswordFor(name);
        var expected = ReadUnchecked(name, password);

        using var stream = OpenArchiveStream(name);
        using var shortRead = new ShortReadStream(stream);
        using var asyncStream = new AsyncOnlyStream(shortRead, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(password),
            CancellationToken.None
        );
        var index = 0;
        await foreach (var entry in archive.EntriesAsync)
        {
            if (entry.IsDirectory)
            {
                continue;
            }
            using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
            var data = await ReadAsync(input, useCopyTo: index++ % 2 == 0);
            Assert.Equal(expected[entry.Key!], data);
        }
    }

    [Theory]
    [MemberData(nameof(ValidArchives))]
    public void Reader_Valid_Entries_Read_Without_Error(string name)
    {
        var password = PasswordFor(name);
        var expected = ReadUnchecked(name, password);

        using var stream = OpenArchiveStream(name);
        using var shortRead = new ShortReadStream(stream);
        using var archive = SevenZipArchive.OpenArchive(shortRead, Options(password));
        using var reader = archive.ExtractAllEntries();
        var index = 0;
        while (reader.MoveToNextEntry())
        {
            if (reader.Entry.IsDirectory)
            {
                continue;
            }
            byte[] data;
            switch (index++ % 3)
            {
                case 0:
                {
                    using var input = reader.OpenEntryStream();
                    data = Read(input, ReadMethod.CopyTo, reader.Entry.Size);
                    break;
                }
                case 1:
                {
                    using var input = reader.OpenEntryStream();
                    data = Read(input, ReadMethod.ReadByte, reader.Entry.Size);
                    break;
                }
                default:
                {
                    using var output = new MemoryStream();
                    reader.WriteEntryTo(output);
                    data = output.ToArray();
                    break;
                }
            }
            Assert.Equal(expected[reader.Entry.Key!], data);
        }
        Assert.False(reader.Cancelled);
    }

    [Theory]
    [MemberData(nameof(ValidAsyncArchives))]
    public async Task Reader_Valid_Entries_Read_Without_Error_Async(string name)
    {
        var password = PasswordFor(name);
        var expected = ReadUnchecked(name, password);

        using var stream = OpenArchiveStream(name);
        using var shortRead = new ShortReadStream(stream);
        using var asyncStream = new AsyncOnlyStream(shortRead, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(password),
            CancellationToken.None
        );
        await using var reader = await archive.ExtractAllEntriesAsync();
        var index = 0;
        while (await reader.MoveToNextEntryAsync(CancellationToken.None))
        {
            if (reader.Entry.IsDirectory)
            {
                continue;
            }
            byte[] data;
            switch (index++ % 3)
            {
                case 0:
                {
                    await using var input = await reader.OpenEntryStreamAsync(
                        CancellationToken.None
                    );
                    data = await ReadAsync(input, useCopyTo: true);
                    break;
                }
                case 1:
                {
                    await using var input = await reader.OpenEntryStreamAsync(
                        CancellationToken.None
                    );
                    data = await ReadAsync(input, useCopyTo: false);
                    break;
                }
                default:
                {
                    using var output = new MemoryStream();
                    await reader.WriteEntryToAsync(output, CancellationToken.None);
                    data = output.ToArray();
                    break;
                }
            }
            Assert.Equal(expected[reader.Entry.Key!], data);
        }
        Assert.False(reader.Cancelled);
    }

    [Theory]
    [MemberData(nameof(CorruptibleArchives))]
    public void Archive_Stored_Crc_Mismatch_Throws(string name)
    {
        foreach (var method in ReadMethods)
        {
            using var stream = OpenArchiveStream(name);
            using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
            var entry = CorruptFirstFileCrc(archive.Entries);

            // Disposal after the mismatch must not throw again.
            var exception = Assert.Throws<InvalidFormatException>(() =>
            {
                using var input = entry.OpenEntryStream();
                Read(input, method, entry.Size);
            });
            AssertCrcMismatch(exception, entry);
        }
    }

    [Theory]
    [MemberData(nameof(CorruptibleArchives))]
    public async Task Archive_Stored_Crc_Mismatch_Throws_Async(string name)
    {
        foreach (var useCopyTo in new[] { true, false })
        {
            using var stream = OpenArchiveStream(name);
            using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
            await using var archive = await SevenZipArchive.OpenAsyncArchive(
                asyncStream,
                Options(null),
                CancellationToken.None
            );
            var entry = CorruptFirstFileCrc(await archive.EntriesAsync.ToListAsync());

            var exception = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            {
                using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
                await ReadAsync(input, useCopyTo);
            });
            AssertCrcMismatch(exception, entry);
        }
    }

    [Theory]
    [MemberData(nameof(CorruptibleArchives))]
    public void Archive_WriteTo_Without_Options_Throws_On_Stored_Crc_Mismatch(string name)
    {
        using var stream = OpenArchiveStream(name);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
        var entry = CorruptFirstFileCrc(archive.Entries);

        var exception = Assert.Throws<InvalidFormatException>(() => entry.WriteTo(Stream.Null));
        AssertCrcMismatch(exception, entry);
    }

    [Theory]
    [MemberData(nameof(CorruptibleArchives))]
    public void Reader_Stored_Crc_Mismatch_Throws(string name)
    {
        for (var mode = 0; mode < 3; mode++)
        {
            using var stream = OpenArchiveStream(name);
            using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
            var entry = CorruptFirstFileCrc(archive.Entries);
            using var reader = archive.ExtractAllEntries();
            MoveTo(reader, entry.Key!);

            var exception = Assert.Throws<InvalidFormatException>(() =>
            {
                switch (mode)
                {
                    case 0:
                    {
                        using var input = reader.OpenEntryStream();
                        input.CopyTo(Stream.Null);
                        break;
                    }
                    case 1:
                    {
                        using var input = reader.OpenEntryStream();
                        while (input.ReadByte() >= 0) { }
                        break;
                    }
                    default:
                        reader.WriteEntryTo(Stream.Null);
                        break;
                }
            });
            AssertCrcMismatch(exception, entry);
        }
    }

    [Theory]
    [MemberData(nameof(CorruptibleArchives))]
    public async Task Reader_Stored_Crc_Mismatch_Throws_Async(string name)
    {
        for (var mode = 0; mode < 3; mode++)
        {
            using var stream = OpenArchiveStream(name);
            using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
            await using var archive = await SevenZipArchive.OpenAsyncArchive(
                asyncStream,
                Options(null),
                CancellationToken.None
            );
            var entry = CorruptFirstFileCrc(await archive.EntriesAsync.ToListAsync());
            await using var reader = await archive.ExtractAllEntriesAsync();
            await MoveToAsync(reader, entry.Key!);

            var exception = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            {
                if (mode == 2)
                {
                    await reader.WriteEntryToAsync(Stream.Null, CancellationToken.None);
                    return;
                }
                await using var input = await reader.OpenEntryStreamAsync(CancellationToken.None);
                await ReadAsync(input, useCopyTo: mode == 0);
            });
            AssertCrcMismatch(exception, entry);
        }
    }

    [Theory]
    [MemberData(nameof(AllReadMethods))]
    public void Archive_Flipped_Data_Byte_Throws(ReadMethod method)
    {
        using var stream = CreateCopyArchive(flipFirstByte: true);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
        var entries = archive.Entries.ToList();

        var exception = Assert.Throws<InvalidFormatException>(() =>
        {
            using var input = entries[0].OpenEntryStream();
            Read(input, method, entries[0].Size);
        });
        AssertCrcMismatch(exception, entries[0]);

        // The second entry is intact.
        using var second = entries[1].OpenEntryStream();
        Assert.Equal("CD", Encoding.ASCII.GetString(Read(second, method, entries[1].Size)));
    }

    [Fact]
    public async Task Archive_Flipped_Data_Byte_Throws_Async()
    {
        using var stream = CreateCopyArchive(flipFirstByte: true);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null),
            CancellationToken.None
        );
        var entries = await archive.EntriesAsync.ToListAsync();

        var exception = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            using var input = await entries[0].OpenEntryStreamAsync(CancellationToken.None);
            await ReadAsync(input, useCopyTo: false);
        });
        AssertCrcMismatch(exception, entries[0]);

        using var second = await entries[1].OpenEntryStreamAsync(CancellationToken.None);
        Assert.Equal("CD", Encoding.ASCII.GetString(await ReadAsync(second, useCopyTo: true)));
    }

    [Fact]
    public void Archive_Flipped_Data_Byte_Is_Returned_When_Disabled()
    {
        using var stream = CreateCopyArchive(flipFirstByte: true);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null, false));
        var entry = archive.Entries.First();

        using var input = entry.OpenEntryStream();
        Assert.Equal("@B", Encoding.ASCII.GetString(Read(input, ReadMethod.CopyTo, entry.Size)));
    }

    // The first entry is not marked solid, so after its CRC mismatch the reader goes on
    // with the next entry of the folder, whose own CRC is checked.
    [Fact]
    public void Reader_Continues_After_Mismatch_At_Entry_Boundary()
    {
        using var stream = CreateCopyArchive(flipFirstByte: true);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
        using var reader = archive.ExtractAllEntries();

        Assert.True(reader.MoveToNextEntry());
        Assert.False(reader.Entry.IsSolid);
        Assert.Throws<InvalidFormatException>(() =>
        {
            using var input = reader.OpenEntryStream();
            input.CopyTo(Stream.Null);
        });
        Assert.False(reader.Cancelled);

        Assert.True(reader.MoveToNextEntry());
        using var output = new MemoryStream();
        reader.WriteEntryTo(output);
        Assert.Equal("CD", Encoding.ASCII.GetString(output.ToArray()));
        Assert.False(reader.MoveToNextEntry());
    }

    [Fact]
    public async Task Reader_Continues_After_Mismatch_At_Entry_Boundary_Async()
    {
        using var stream = CreateCopyArchive(flipFirstByte: true);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null),
            CancellationToken.None
        );
        await using var reader = await archive.ExtractAllEntriesAsync();

        Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await using var input = await reader.OpenEntryStreamAsync(CancellationToken.None);
            await ReadAsync(input, useCopyTo: true);
        });
        Assert.False(reader.Cancelled);

        Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
        using var output = new MemoryStream();
        await reader.WriteEntryToAsync(output, CancellationToken.None);
        Assert.Equal("CD", Encoding.ASCII.GetString(output.ToArray()));
        Assert.False(await reader.MoveToNextEntryAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("7Zip.nonsolid.7z")]
    [InlineData("7Zip.LZMA2.7z")]
    public void Nonsolid_Reader_Continues_After_Mismatch(string name)
    {
        var expected = ReadUnchecked(name, null);
        using var stream = OpenArchiveStream(name);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
        var corrupted = CorruptFirstFileCrc(archive.Entries);
        Assert.False(corrupted.IsSolid);
        using var reader = archive.ExtractAllEntries();

        var read = 0;
        while (reader.MoveToNextEntry())
        {
            if (reader.Entry.IsDirectory)
            {
                continue;
            }
            using var output = new MemoryStream();
            if (reader.Entry.Key == corrupted.Key)
            {
                Assert.Throws<InvalidFormatException>(() => reader.WriteEntryTo(output));
                Assert.False(reader.Cancelled);
                continue;
            }
            reader.WriteEntryTo(output);
            Assert.Equal(expected[reader.Entry.Key!], output.ToArray());
            read++;
        }
        Assert.True(read > 0);
    }

    // An entry marked solid cancels the reader after a mismatch, as for RAR.
    [Fact]
    public void Solid_Reader_Is_Cancelled_After_Mismatch()
    {
        using var stream = OpenArchiveStream("7Zip.solid.7z");
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
        var corrupted = archive.Entries.First(e => e.IsSolid && e.Size > 0);
        CorruptCrc(corrupted);
        using var reader = archive.ExtractAllEntries();
        MoveTo(reader, corrupted.Key!);

        Assert.Throws<InvalidFormatException>(() =>
        {
            using var input = reader.OpenEntryStream();
            input.CopyTo(Stream.Null);
        });
        Assert.True(reader.Cancelled);
        Assert.Throws<ReaderCancelledException>(() => reader.MoveToNextEntry());
    }

    [Fact]
    public async Task Solid_Reader_Is_Cancelled_After_Mismatch_Async()
    {
        using var stream = OpenArchiveStream("7Zip.solid.7z");
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null),
            CancellationToken.None
        );
        var corrupted = (await archive.EntriesAsync.ToListAsync()).First(e =>
            e.IsSolid && e.Size > 0
        );
        CorruptCrc(corrupted);
        await using var reader = await archive.ExtractAllEntriesAsync();
        await MoveToAsync(reader, corrupted.Key!);

        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await using var input = await reader.OpenEntryStreamAsync(CancellationToken.None);
            await ReadAsync(input, useCopyTo: true);
        });
        Assert.True(reader.Cancelled);
        await Assert.ThrowsAsync<ReaderCancelledException>(async () =>
            await reader.MoveToNextEntryAsync(CancellationToken.None)
        );
    }

    // The archive API can still read the rest of a solid folder after a mismatch.
    [Fact]
    public void Archive_Reads_Other_Entries_After_Mismatch()
    {
        var expected = ReadUnchecked("7Zip.solid.7z", null);
        using var stream = OpenArchiveStream("7Zip.solid.7z");
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
        var corrupted = CorruptFirstFileCrc(archive.Entries);

        Assert.Throws<InvalidFormatException>(() =>
        {
            using var input = corrupted.OpenEntryStream();
            input.CopyTo(Stream.Null);
        });
        foreach (var entry in archive.Entries.Where(e => !e.IsDirectory && e != corrupted))
        {
            using var input = entry.OpenEntryStream();
            Assert.Equal(expected[entry.Key!], Read(input, ReadMethod.CopyTo, entry.Size));
        }
    }

    [Fact]
    public void Aes_Entry_Crc_Mismatch_Throws_CryptographicException()
    {
        using var stream = OpenArchiveStream("7Zip.LZMA.Aes.7z");
        using var archive = SevenZipArchive.OpenArchive(stream, Options("testpassword"));
        var entry = CorruptFirstFileCrc(archive.Entries);

        var exception = Assert.Throws<CryptographicException>(() =>
        {
            using var input = entry.OpenEntryStream();
            input.CopyTo(Stream.Null);
        });
        AssertCrcMismatch(Assert.IsType<InvalidFormatException>(exception.InnerException), entry);

        using var reader = archive.ExtractAllEntries();
        MoveTo(reader, entry.Key!);
        Assert.Throws<CryptographicException>(() => reader.WriteEntryTo(Stream.Null));
    }

    [Fact]
    public async Task Aes_Entry_Crc_Mismatch_Throws_CryptographicException_Async()
    {
        using var stream = OpenArchiveStream("7Zip.LZMA2.Aes.7z");
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options("testpassword"),
            CancellationToken.None
        );
        var entry = CorruptFirstFileCrc(await archive.EntriesAsync.ToListAsync());

        var exception = await Assert.ThrowsAsync<CryptographicException>(async () =>
        {
            using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
            await ReadAsync(input, useCopyTo: true);
        });
        AssertCrcMismatch(Assert.IsType<InvalidFormatException>(exception.InnerException), entry);

        await using var reader = await archive.ExtractAllEntriesAsync();
        await MoveToAsync(reader, entry.Key!);
        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await reader.WriteEntryToAsync(Stream.Null, CancellationToken.None)
        );
    }

    [Theory]
    [MemberData(nameof(CorruptibleArchives))]
    public void Option_Off_Reads_Corrupt_Entry(string name)
    {
        var expected = ReadUnchecked(name, null);
        using var stream = OpenArchiveStream(name);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null, false));
        var entry = CorruptFirstFileCrc(archive.Entries);

        using (var input = entry.OpenEntryStream())
        {
            Assert.Equal(expected[entry.Key!], Read(input, ReadMethod.CopyTo, entry.Size));
        }
        entry.WriteTo(Stream.Null);

        using var reader = archive.ExtractAllEntries();
        MoveTo(reader, entry.Key!);
        using var output = new MemoryStream();
        reader.WriteEntryTo(output);
        Assert.Equal(expected[entry.Key!], output.ToArray());
    }

    [Fact]
    public async Task Option_Off_Reads_Corrupt_Entry_Async()
    {
        var expected = ReadUnchecked("7Zip.LZMA2.7z", null);
        using var stream = OpenArchiveStream("7Zip.LZMA2.7z");
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null, false),
            CancellationToken.None
        );
        var entry = CorruptFirstFileCrc(await archive.EntriesAsync.ToListAsync());

        using (var input = await entry.OpenEntryStreamAsync(CancellationToken.None))
        {
            Assert.Equal(expected[entry.Key!], await ReadAsync(input, useCopyTo: true));
        }

        await using var reader = await archive.ExtractAllEntriesAsync();
        await MoveToAsync(reader, entry.Key!);
        using var output = new MemoryStream();
        await reader.WriteEntryToAsync(output, CancellationToken.None);
        Assert.Equal(expected[entry.Key!], output.ToArray());
    }

    [Theory]
    [InlineData("7Zip.LZMA.7z")]
    [InlineData("7Zip.solid.7z")]
    [InlineData("7Zip.Copy.7z")]
    public void Partial_Read_Then_Dispose_Does_Not_Throw(string name)
    {
        using var stream = OpenArchiveStream(name);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
        var entry = CorruptFirstFileCrc(archive.Entries);
        var prefix = new byte[10];

        using (var input = entry.OpenEntryStream())
        {
            input.ReadExact(prefix, 0, prefix.Length);
        }

        using var reader = archive.ExtractAllEntries();
        MoveTo(reader, entry.Key!);
        using (var input = reader.OpenEntryStream())
        {
            input.ReadExact(prefix, 0, prefix.Length);
        }
        Assert.False(reader.Cancelled);
        while (reader.MoveToNextEntry()) { }

        // The check is still active for a complete read.
        Assert.Throws<InvalidFormatException>(() => entry.WriteTo(Stream.Null));
    }

    [Theory]
    [InlineData("7Zip.LZMA.7z")]
    [InlineData("7Zip.solid.7z")]
    public async Task Partial_Read_Then_Dispose_Does_Not_Throw_Async(string name)
    {
        using var stream = OpenArchiveStream(name);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null),
            CancellationToken.None
        );
        var entry = CorruptFirstFileCrc(await archive.EntriesAsync.ToListAsync());
        var prefix = new byte[10];

        using (var input = await entry.OpenEntryStreamAsync(CancellationToken.None))
        {
            await ReadPrefixAsync(input, prefix);
        }

        await using var reader = await archive.ExtractAllEntriesAsync();
        await MoveToAsync(reader, entry.Key!);
        await using (var input = await reader.OpenEntryStreamAsync(CancellationToken.None))
        {
            await ReadPrefixAsync(input, prefix);
        }
        Assert.False(reader.Cancelled);
        while (await reader.MoveToNextEntryAsync(CancellationToken.None)) { }
    }

    [Theory]
    [InlineData("7Zip.LZMA.7z")]
    [InlineData("7Zip.solid.7z")]
    [InlineData("7Zip.nonsolid.7z")]
    public void Skipped_Entries_Are_Not_Checked(string name)
    {
        using var stream = OpenArchiveStream(name);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
        var files = CorruptAllFileCrcs(archive.Entries);
        using var reader = archive.ExtractAllEntries();

        var count = 0;
        while (reader.MoveToNextEntry())
        {
            count++;
        }
        Assert.Equal(archive.Entries.Count(), count);
        Assert.True(files > 0);
    }

    [Theory]
    [InlineData("7Zip.LZMA.7z")]
    [InlineData("7Zip.solid.7z")]
    [InlineData("7Zip.nonsolid.7z")]
    public async Task Skipped_Entries_Are_Not_Checked_Async(string name)
    {
        using var stream = OpenArchiveStream(name);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null),
            CancellationToken.None
        );
        var entries = await archive.EntriesAsync.ToListAsync();
        var files = CorruptAllFileCrcs(entries);
        await using var reader = await archive.ExtractAllEntriesAsync();

        var count = 0;
        while (await reader.MoveToNextEntryAsync(CancellationToken.None))
        {
            count++;
        }
        Assert.Equal(entries.Count, count);
        Assert.True(files > 0);
    }

    // A short entry still reports the missing data, not a CRC mismatch.
    [Fact]
    public void Short_Entry_With_Crc_Throws_IncompleteArchiveException()
    {
        using var stream = CreateCopyArchive(flipFirstByte: false, folderSize: 8, firstSize: 6);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null));
        var entry = archive.Entries.First();

        using (var input = entry.OpenEntryStream())
        {
            Assert.IsType<SevenZipCrcStream>(input);
            Assert.Throws<IncompleteArchiveException>(() => input.CopyTo(Stream.Null));
        }

        using var reader = archive.ExtractAllEntries();
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<IncompleteArchiveException>(() =>
        {
            using var input = reader.OpenEntryStream();
            input.CopyTo(Stream.Null);
        });
    }

    [Fact]
    public async Task Short_Entry_With_Crc_Throws_IncompleteArchiveException_Async()
    {
        using var stream = CreateCopyArchive(flipFirstByte: false, folderSize: 8, firstSize: 6);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null),
            CancellationToken.None
        );
        var entry = (await archive.EntriesAsync.ToListAsync()).First();

        await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
        {
            using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
            await ReadAsync(input, useCopyTo: false);
        });

        await using var reader = await archive.ExtractAllEntriesAsync();
        Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
        await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
        {
            await using var input = await reader.OpenEntryStreamAsync(CancellationToken.None);
            await ReadAsync(input, useCopyTo: true);
        });
    }

    // Extraction relies on the entry stream's check instead of adding its own.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Extraction_Adds_Checksum_Stream_Only_When_Entry_Stream_Does_Not_Check(
        bool checkSevenZipCrc
    )
    {
        using var stream = OpenArchiveStream("7Zip.LZMA2.7z");
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null, checkSevenZipCrc));
        var entry = archive.Entries.First(e => !e.IsDirectory && e.Size > 0);
        using var reader = archive.ExtractAllEntries();
        MoveTo(reader, entry.Key!);

        foreach (var candidate in new IEntry[] { entry, reader.Entry })
        {
            using var source = new MemoryStream();
            var wrapped = IEntryExtensions.WrapWithChecksumValidation(
                candidate,
                source,
                new ExtractionOptions()
            );
            if (checkSevenZipCrc)
            {
                Assert.Same(source, wrapped);
            }
            else
            {
                Assert.IsType<ChecksumValidationStream>(wrapped);
            }
        }
    }

    [Theory]
    [MemberData(nameof(OptionMatrix))]
    public void WriteToFile_Option_Matrix(bool checkSevenZipCrc, bool checkCrc)
    {
        using var stream = OpenArchiveStream("7Zip.LZMA2.7z");
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null, checkSevenZipCrc));
        var entry = CorruptFirstFileCrc(archive.Entries);
        var destination = Path.Combine(SCRATCH_FILES_PATH, "crc-matrix.bin");

        AssertMatrix(checkSevenZipCrc || checkCrc, entry, () =>
            entry.WriteToFile(destination, Extraction(checkCrc))
        );
    }

    [Theory]
    [MemberData(nameof(OptionMatrix))]
    public void WriteToDirectory_Option_Matrix(bool checkSevenZipCrc, bool checkCrc)
    {
        using var stream = OpenArchiveStream("7Zip.solid.7z");
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null, checkSevenZipCrc));
        var entry = CorruptFirstFileCrc(archive.Entries);

        AssertMatrix(checkSevenZipCrc || checkCrc, entry, () =>
            archive.WriteToDirectory(SCRATCH_FILES_PATH, Extraction(checkCrc))
        );
    }

    [Theory]
    [MemberData(nameof(OptionMatrix))]
    public void Reader_Extraction_Option_Matrix(bool checkSevenZipCrc, bool checkCrc)
    {
        using var stream = OpenArchiveStream("7Zip.nonsolid.7z");
        using var archive = SevenZipArchive.OpenArchive(stream, Options(null, checkSevenZipCrc));
        var entry = CorruptFirstFileCrc(archive.Entries);
        using var reader = archive.ExtractAllEntries();

        AssertMatrix(checkSevenZipCrc || checkCrc, entry, () =>
            reader.WriteAllToDirectory(SCRATCH_FILES_PATH, Extraction(checkCrc))
        );
    }

    [Theory]
    [MemberData(nameof(OptionMatrix))]
    public async Task WriteToFileAsync_Option_Matrix(bool checkSevenZipCrc, bool checkCrc)
    {
        using var stream = OpenArchiveStream("7Zip.LZMA2.7z");
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null, checkSevenZipCrc),
            CancellationToken.None
        );
        var entry = CorruptFirstFileCrc(await archive.EntriesAsync.ToListAsync());
        var destination = Path.Combine(SCRATCH_FILES_PATH, "crc-matrix-async.bin");

        await AssertMatrixAsync(checkSevenZipCrc || checkCrc, entry, async () =>
            await entry.WriteToFileAsync(destination, Extraction(checkCrc), CancellationToken.None)
        );
    }

    [Theory]
    [MemberData(nameof(OptionMatrix))]
    public async Task WriteToDirectoryAsync_Option_Matrix(bool checkSevenZipCrc, bool checkCrc)
    {
        using var stream = OpenArchiveStream("7Zip.solid.7z");
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null, checkSevenZipCrc),
            CancellationToken.None
        );
        var entry = CorruptFirstFileCrc(await archive.EntriesAsync.ToListAsync());

        await AssertMatrixAsync(checkSevenZipCrc || checkCrc, entry, async () =>
            await archive.WriteToDirectoryAsync(
                SCRATCH_FILES_PATH,
                Extraction(checkCrc),
                cancellationToken: CancellationToken.None
            )
        );
    }

    [Theory]
    [MemberData(nameof(OptionMatrix))]
    public async Task Reader_Extraction_Option_Matrix_Async(bool checkSevenZipCrc, bool checkCrc)
    {
        using var stream = OpenArchiveStream("7Zip.nonsolid.7z");
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            asyncStream,
            Options(null, checkSevenZipCrc),
            CancellationToken.None
        );
        var entry = CorruptFirstFileCrc(await archive.EntriesAsync.ToListAsync());
        await using var reader = await archive.ExtractAllEntriesAsync();

        await AssertMatrixAsync(checkSevenZipCrc || checkCrc, entry, async () =>
            await reader.WriteAllToDirectoryAsync(
                SCRATCH_FILES_PATH,
                Extraction(checkCrc),
                CancellationToken.None
            )
        );
    }

    private static void AssertMatrix(bool throws, IEntry entry, Action extract)
    {
        if (throws)
        {
            AssertCrcMismatch(Assert.Throws<InvalidFormatException>(extract), entry);
        }
        else
        {
            extract();
        }
    }

    private static async Task AssertMatrixAsync(bool throws, IEntry entry, Func<Task> extract)
    {
        if (throws)
        {
            AssertCrcMismatch(await Assert.ThrowsAsync<InvalidFormatException>(extract), entry);
        }
        else
        {
            await extract();
        }
    }

    private static ExtractionOptions Extraction(bool checkCrc) =>
        new()
        {
            CheckCrc = checkCrc,
            ExtractFullPath = true,
            Overwrite = true,
        };

    private static void AssertCrcMismatch(Exception exception, IEntry entry)
    {
        Assert.Contains("CRC mismatch", exception.Message);
        Assert.Contains(entry.Key!, exception.Message);
    }

    private static string? PasswordFor(string name) =>
        name.Contains(".Aes.") ? "testpassword" : null;

    private static ReaderOptions Options(string? password, bool checkSevenZipCrc = true) =>
        ReaderOptions.ForExternalStream.WithPassword(password) with
        {
            CheckSevenZipCrc = checkSevenZipCrc,
        };

    private static MemoryStream OpenArchiveStream(string name) =>
        new(File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, name)));

    // The data of every file, read without the entry stream check.
    private static Dictionary<string, byte[]> ReadUnchecked(string name, string? password)
    {
        using var stream = OpenArchiveStream(name);
        using var archive = SevenZipArchive.OpenArchive(stream, Options(password, false));
        var entries = new Dictionary<string, byte[]>();
        foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
        {
            using var input = entry.OpenEntryStream();
            Assert.IsNotType<SevenZipCrcStream>(input);
            using var output = new MemoryStream();
            input.CopyTo(output);
            entries.Add(entry.Key!, output.ToArray());
        }
        return entries;
    }

    private static byte[] Read(Stream input, ReadMethod method, long size)
    {
        using var output = new MemoryStream();
        switch (method)
        {
            case ReadMethod.CopyTo:
                input.CopyTo(output);
                break;
            case ReadMethod.ReadByte:
                int value;
                while ((value = input.ReadByte()) >= 0)
                {
                    output.WriteByte((byte)value);
                }
                break;
#if !LEGACY_DOTNET
            case ReadMethod.Span:
                var buffer = new byte[37];
                int read;
                while ((read = input.Read(buffer.AsSpan())) > 0)
                {
                    output.Write(buffer, 0, read);
                }
                break;
#endif
            case ReadMethod.Exact:
                // Exactly the declared size, without a final read that returns 0.
                var exact = new byte[size];
                input.ReadExact(exact, 0, exact.Length);
                output.Write(exact, 0, exact.Length);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(method));
        }
        return output.ToArray();
    }

    private static async Task<byte[]> ReadAsync(Stream input, bool useCopyTo)
    {
        using var output = new MemoryStream();
        if (useCopyTo)
        {
            await input.CopyToAsync(output, 81920, CancellationToken.None);
            return output.ToArray();
        }

        var buffer = new byte[37];
        int read;
#if LEGACY_DOTNET
        while ((read = await input.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None)) > 0)
#else
        while ((read = await input.ReadAsync(buffer.AsMemory(), CancellationToken.None)) > 0)
#endif
        {
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static async Task ReadPrefixAsync(Stream input, byte[] prefix)
    {
        var total = 0;
        while (total < prefix.Length)
        {
            var read = await input.ReadAsync(
                prefix,
                total,
                prefix.Length - total,
                CancellationToken.None
            );
            Assert.True(read > 0);
            total += read;
        }
    }

    private static void MoveTo(IReader reader, string key)
    {
        while (reader.MoveToNextEntry())
        {
            if (reader.Entry.Key == key)
            {
                return;
            }
        }
        Assert.Fail($"Entry '{key}' not found.");
    }

    private static async Task MoveToAsync(IAsyncReader reader, string key)
    {
        while (await reader.MoveToNextEntryAsync(CancellationToken.None))
        {
            if (reader.Entry.Key == key)
            {
                return;
            }
        }
        Assert.Fail($"Entry '{key}' not found.");
    }

    private static TEntry CorruptFirstFileCrc<TEntry>(IEnumerable<TEntry> entries)
        where TEntry : IArchiveEntry
    {
        var entry = entries.First(e => !e.IsDirectory && e.Size > 0);
        CorruptCrc(entry);
        return entry;
    }

    private static int CorruptAllFileCrcs<TEntry>(IEnumerable<TEntry> entries)
        where TEntry : IArchiveEntry
    {
        var count = 0;
        foreach (var entry in entries.Where(e => !e.IsDirectory && e.Size > 0))
        {
            CorruptCrc(entry);
            count++;
        }
        return count;
    }

    private static void CorruptCrc(IArchiveEntry entry)
    {
        var sevenZipEntry = Assert.IsAssignableFrom<SevenZipEntry>(entry);
        var crc = sevenZipEntry.FilePart.Header.Crc.NotNull();
        sevenZipEntry.FilePart.Header.Crc = crc ^ 0xFFFFFFFF;
    }

    // One Copy folder over "ABCD" with files "a" (firstSize bytes) and "b" (the rest), whose
    // CRCs are stored for "AB" and "CD". flipFirstByte damages the packed data after the CRCs
    // were computed. A folderSize larger than 4 declares more data than is packed.
    private static MemoryStream CreateCopyArchive(
        bool flipFirstByte,
        byte folderSize = 4,
        byte firstSize = 2
    )
    {
        var packedData = Encoding.ASCII.GetBytes("ABCD");
        var crcA = Crc(packedData, 0, 2);
        var crcB = Crc(packedData, 2, 2);
        if (flipFirstByte)
        {
            packedData[0] ^= 0x01;
        }
        byte[] header =
        [
            .. Hex("0104060001"),
            0x09,
            (byte)packedData.Length,
            0x00,
            .. Hex("070B0100010100"),
            0x0C,
            folderSize,
            0x00,
            .. Hex("080D0209"),
            firstSize,
            0x0A,
            0x01,
            .. BitConverter.GetBytes(crcA),
            .. BitConverter.GetBytes(crcB),
            0x00,
            0x00,
            .. Hex("050211090061000000620000000000"),
        ];
        var stream = new MemoryStream();
        SevenZipSignatureHeaderWriter.WriteFinal(
            stream,
            (ulong)packedData.Length,
            (ulong)header.Length,
            Crc(header, 0, header.Length)
        );
        stream.Write(packedData, 0, packedData.Length);
        stream.Write(header, 0, header.Length);
        stream.Position = 0;
        return stream;
    }

    private static uint Crc(byte[] data, int offset, int count) =>
        Crc32Stream.Compute(
            Crc32Stream.DEFAULT_POLYNOMIAL,
            Crc32Stream.DEFAULT_SEED,
            data.AsSpan(offset, count)
        );

    private static byte[] Hex(string hex)
    {
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
        }
        return bytes;
    }
}
