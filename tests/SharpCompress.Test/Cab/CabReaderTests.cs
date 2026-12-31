using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Cab;
using SharpCompress.Detection;
using SharpCompress.Factories;
using SharpCompress.Readers;
using SharpCompress.Readers.Cab;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Cab;

public class CabReaderTests : ReaderTests
{
    public CabReaderTests()
    {
        UseExtensionInsteadOfNameToVerify = true;
    }

    [Theory]
    [InlineData("Cab.none.cab", CompressionType.None)]
    [InlineData("Cab.mszip.cab", CompressionType.Deflate)]
    [InlineData("Cab.lzx.cab", CompressionType.Lzx)]
    public void Cab_Read(string fileName, CompressionType compressionType) =>
        Read(fileName, compressionType);

    [Theory]
    [InlineData("Cab.none.cab", CompressionType.None)]
    [InlineData("Cab.mszip.cab", CompressionType.Deflate)]
    [InlineData("Cab.lzx.cab", CompressionType.Lzx)]
    public Task Cab_Read_Async(string fileName, CompressionType compressionType) =>
        ReadAsync(fileName, compressionType);

    [Theory]
    [InlineData("Cab.mszip.largefile.cab", 1)]
    [InlineData("Cab.mszip.largefile.cab", 4093)]
    [InlineData("Cab.mszip.largefile.cab", 100_000)]
    [InlineData("Cab.lzx.largefile.cab", 1)]
    [InlineData("Cab.lzx.largefile.cab", 4093)]
    [InlineData("Cab.lzx.largefile.cab", 100_000)]
    public async Task Cab_LargeFile_ReadInChunks(string fileName, int chunkSize)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, fileName);
        var expected = File.ReadAllBytes(Path.Combine(MISC_TEST_FILES_PATH, "alice29.txt"));

        using (var reader = CabReader.OpenReader(path))
        {
            Assert.True(reader.MoveToNextEntry());
            Assert.Equal(expected.Length, reader.Entry.Size);
            using var entryStream = reader.OpenEntryStream();
            using var output = new MemoryStream();
            // Read into the middle of a larger buffer to verify offset and count are honoured.
            var buffer = new byte[chunkSize + 10];
            int read;
            while ((read = entryStream.Read(buffer, 5, chunkSize)) > 0)
            {
                output.Write(buffer, 5, read);
            }
            Assert.Equal(expected, output.ToArray());
        }

        await using var asyncReader = await CabReader.OpenAsyncReader(path);
        Assert.True(await asyncReader.MoveToNextEntryAsync());
        using var asyncOutput = new MemoryStream();
        await asyncReader.WriteEntryToAsync(asyncOutput);
        Assert.Equal(expected, asyncOutput.ToArray());
        Assert.False(await asyncReader.MoveToNextEntryAsync());
    }

    [Fact]
    public async Task Cab_Detection_ReaderOnly_MsZipIsDeflate()
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, "Cab.mszip.cab");
        foreach (
            var info in new[]
            {
                ArchiveDetector.DetectArchive(path),
                await ArchiveDetector.DetectArchiveAsync(path),
            }
        )
        {
            Assert.NotNull(info);
            Assert.Equal(ArchiveType.Cab, info.ContainerType);
            Assert.Equal(ArchiveAccessMode.Reader, info.SupportedApis);
            Assert.Null(info.OuterCompressionType);
        }

        using var reader = ReaderFactory.OpenReader(path);
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(ArchiveType.Cab, reader.Type);
        Assert.Equal(CompressionType.Deflate, reader.Entry.CompressionType);
        Assert.Null(reader.Entry.Crc);
    }

    /// <summary>
    /// The other LZX archives have no blocks with a tree for the low bits of the distances.
    /// </summary>
    [Fact]
    public void Cab_Lzx_AlignedOffsets()
    {
        using var reader = CabReader.OpenReader(
            Path.Combine(TEST_ARCHIVES_PATH, "Cab.lzx.aligned.cab")
        );
        Assert.True(reader.MoveToNextEntry());
        using var output = new MemoryStream();
        reader.WriteEntryTo(output);
        Assert.Equal(CreateRecords(80_000), output.ToArray());
    }

    // Repeats earlier records at distances that are a multiple of 8, with new bytes in between.
    private static byte[] CreateRecords(int size)
    {
        var random = 1u;
        int Next()
        {
            random = (random * 1103515245 + 12345) & 0x7FFFFFFF;
            return (int)(random >> 16);
        }

        var data = new List<byte>();
        while (data.Count < size)
        {
            if (data.Count >= 2048)
            {
                var records = Math.Min(data.Count, 24_000) / 8 - 4;
                var start = data.Count - 8 * (4 + Next() % records);
                for (var i = 0; i < 24; i++)
                {
                    data.Add(data[start + i]);
                }
            }
            for (var i = 0; i < 8; i++)
            {
                data.Add((byte)Next());
            }
        }
        return data.ToArray();
    }

    [Fact]
    public async Task Cab_Lzx_EntriesCanBeSkipped()
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, "Cab.lzx.cab");
        using var reader = ReaderFactory.OpenReader(path);
        Assert.True(reader.MoveToNextEntry());
        Assert.True(reader.MoveToNextEntry());
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("jpg/test.jpg", reader.Entry.Key);
        using var output = new MemoryStream();
        reader.WriteEntryTo(output);

        using var all = new MemoryStream();
        await using var asyncReader = await CabReader.OpenAsyncReader(path);
        while (await asyncReader.MoveToNextEntryAsync())
        {
            all.SetLength(0);
            await asyncReader.WriteEntryToAsync(all);
        }
        Assert.Equal(all.ToArray(), output.ToArray());
    }

    /// <summary>
    /// The decoder has a window of up to 2 MB, which must not stay in memory with the entries.
    /// </summary>
    [Fact]
    public void Cab_Lzx_DecoderIsReleasedWithTheFolder()
    {
        using var reader = CabReader.OpenReader(
            Path.Combine(TEST_ARCHIVES_PATH, "Cab.lzx.largefile.cab")
        );
        Assert.True(reader.MoveToNextEntry());
        using var entry = reader.OpenEntryStream();
        Assert.NotEqual(-1, entry.ReadByte());
        Assert.False(reader.MoveToNextEntry());
        Assert.Throws<ObjectDisposedException>(() => entry.CopyTo(Stream.Null));
    }

    [Fact]
    public void Cab_Quantum_ListsEntriesButDoesNotExtract()
    {
        using var stream = new CabTestArchive().Folder(2, [1, 2, 3]).File("a", 100).Build();
        using var reader = CabReader.OpenReader(stream);
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(CompressionType.Unknown, reader.Entry.CompressionType);
        Assert.Throws<NotSupportedException>(() => reader.OpenEntryStream());
    }

    [Theory]
    [InlineData(0x0F03)]
    [InlineData(0x0003)]
    public void Cab_Lzx_DamagedData_Throws(int method)
    {
        using var stream = new CabTestArchive()
            .Folder((ushort)method, [1, 2, 3])
            .File("a", 3)
            .Build();
        using var reader = CabReader.OpenReader(stream);
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidFormatException>(() => reader.WriteEntryTo(Stream.Null));
    }

    [Fact]
    public async Task Cab_EntryProperties()
    {
        using var stream = new CabTestArchive()
            .Stored("abc")
            .File(@"dir\ağ.txt", 3, attributes: 0x80 | 0x40 | 0x01)
            .Build();
        using var reader = CabReader.OpenReader(stream);
        Assert.Equal(ArchiveType.Cab, reader.Type);
        Assert.True(reader.MoveToNextEntry());

        var entry = reader.Entry;
        Assert.Equal("dir/ağ.txt", entry.Key);
        Assert.Equal(3, entry.Size);
        Assert.Equal(0x01, entry.Attrib);
        Assert.Equal(new DateTime(2025, 1, 1, 12, 0, 0), entry.LastModifiedTime);
        Assert.False(entry.IsDirectory);
        Assert.False(entry.IsEncrypted);
        Assert.Equal("abc", await ReadEntryAsync(reader));
    }

    [Fact]
    public async Task Cab_NameWithoutUtf8Attribute_UsesArchiveEncoding()
    {
        using var stream = new CabTestArchive().Stored("abc").File("ağ.txt", 3).Build();
        var options = ReaderOptions.ForExternalStream.WithArchiveEncoding(
            new ArchiveEncoding { Default = Encoding.GetEncoding(28591) }
        );
        await AssertEntriesAsync(stream, options, ("a\u00C4\u009F.txt", "abc"));
    }

    [Fact]
    public Task Cab_SkippedEntries() =>
        AssertEntriesAsync(
            new CabTestArchive()
                .MsZip("one two ", "three")
                .Folder(3, [1, 2, 3])
                .Stored("four")
                .File("1", 4)
                .File("2", 4, 4)
                .File("3", 5, 8)
                .File("lzx", 100, folder: 1)
                .File("4", 4, folder: 2)
                .Build(),
            null,
            ("1", null),
            ("2", null),
            ("3", "three"),
            ("lzx", null),
            ("4", "four")
        );

    [Fact]
    public Task Cab_FilesAreReadInTheOrderOfTheirData() =>
        AssertEntriesAsync(
            new CabTestArchive()
                .MsZip("abcdef")
                .Stored("xyz")
                .File("x", 3, folder: 1)
                .File("d", 3, 3)
                .File("a", 3)
                .Build(),
            null,
            ("a", "abc"),
            ("d", "def"),
            ("x", "xyz")
        );

    [Fact]
    public Task Cab_FileSpansBlocksAndEmptyFileHasNoData() =>
        AssertEntriesAsync(
            new CabTestArchive()
                .MsZip("ab", "cd", "ef")
                .File("empty", 0)
                .File("middle", 4, 1)
                .File("last", 1, 5)
                .Build(),
            null,
            ("empty", ""),
            ("middle", "bcde"),
            ("last", "f")
        );

    [Theory]
    [InlineData("bcd", "bcd", "bcd")]
    [InlineData(null, "bcd", "bcd")]
    [InlineData(null, null, "bcd")]
    [InlineData("bcd", null, "bcd")]
    [InlineData(null, null, null)]
    public Task Cab_FilesWithSharedData(string? first, string? second, string? third) =>
        AssertEntriesAsync(
            new CabTestArchive()
                .MsZip("ab", "cde")
                .File("first", 3, 1)
                .File("next", 1, 4)
                .File("second", 3, 1)
                .File("third", 3, 1)
                .Build(),
            null,
            ("first", first),
            ("second", second),
            ("third", third),
            ("next", "e")
        );

    [Fact]
    public Task Cab_MsZip_ShortBlocksKeepEarlierHistory()
    {
        // Raw DEFLATE with a preset dictionary: the third block references both predecessors.
        byte[][] packed =
        [
            [67, 75, 203, 72, 205, 201, 201, 87, 40, 207, 47, 202, 73, 1, 0],
            [67, 75, 83, 84, 4, 0],
            [67, 75, 203, 64, 230, 0, 0],
        ];
        var input = new CabTestArchive { WriteChecksums = false }
            .Folder(0, packed)
            .File("a", 26)
            .Build();
        var bytes = input.GetBuffer();
        bytes[36 + 6] = 1;
        var start = BitConverter.ToInt32(bytes, 36);
        var lengths = new byte[] { 11, 2, 13 };
        for (var i = 0; i < packed.Length; i++)
        {
            bytes[start + 6] = lengths[i];
            start += 8 + packed[i].Length;
        }
        return AssertEntriesAsync(input, null, ("a", "hello world!!hello world!!"));
    }

    [Fact]
    public async Task Cab_SharedPrefix_DisposeCompletesCacheAndAdvances()
    {
        var block = new string('a', 32768);
        var blocks = Enumerable.Repeat(block, 33).Append("z").ToArray();
        var size = 33 * block.Length;
        using var input = new CabTestArchive()
            .MsZip(blocks)
            .File("first", size)
            .File("second", size)
            .File("next", 1, size)
            .Build();
        await using var source = new AsyncOnlyStream(input);
        await using var reader = await CabReader.OpenAsyncReader(source);
        Assert.True(await reader.MoveToNextEntryAsync());
        var start = input.Position;
        await using (var entry = await reader.OpenEntryStreamAsync())
        {
            Assert.Equal(start, input.Position);
            var bytes = new byte[3];
            Assert.Equal(1, await entry.ReadAsync(bytes, 1, 1));
            Assert.Equal(new byte[] { 0, 97, 0 }, bytes);
            Assert.InRange(input.Position, start + 1, input.Length - 2);
        }
        var end = input.Position;
        Assert.True(await reader.MoveToNextEntryAsync());
        using var output = new MemoryStream();
        await reader.WriteEntryToAsync(output);
        Assert.Equal(new string('a', size), Encoding.ASCII.GetString(output.ToArray()));
        Assert.Equal(end, input.Position);
        Assert.True(await reader.MoveToNextEntryAsync());
        using var next = new MemoryStream();
        await reader.WriteEntryToAsync(next);
        Assert.Equal("z", Encoding.ASCII.GetString(next.ToArray()));
    }

    [Fact]
    public async Task Cab_SharedFlushAndDisposeFail_PreservesFirstError()
    {
        using var input = new CabTestArchive().Stored("abc").File("a", 3).Build();
        var source = new CabInput(input);
        var header = await CabHeader.ReadAsync(
            source,
            new ReaderOptions().ArchiveEncoding,
            default
        );
        using var decoder = new CabFolderDecoder(source, header.Files[0].Folder);
        var storage = new FailingStorage();
        var error = await Assert.ThrowsAsync<IOException>(async () =>
        {
            using var cache = new CabSharedData();
            using var entry = cache.BeginCopy(decoder, 3, storage);
            await entry.ReadAsync(new byte[3], 0, 3);
        });
        Assert.Equal("flush", error.Message);
        Assert.Equal(1, storage.DisposeCount);
        Assert.True(decoder.IsFaulted);
    }

    private sealed class FailingStorage : MemoryStream
    {
        internal int DisposeCount { get; private set; }

        public override Task FlushAsync(CancellationToken cancellationToken) =>
            Task.FromException(new IOException("flush"));

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            DisposeCount++;
            throw new IOException("dispose");
        }
    }

    [Fact]
    public async Task Cab_SharedReadCancelledDuringBlock_DoesNotDrain()
    {
        using var input = new CabTestArchive()
            .MsZip("abc", "def")
            .File("a", 6)
            .File("b", 6)
            .Build();
        using var cancellation = new CancellationTokenSource();
        await using var source = new CancellingInput(input, cancellation);
        await using var reader = await CabReader.OpenAsyncReader(source);
        Assert.True(await reader.MoveToNextEntryAsync());
        var position = input.Position;
        await using (var entry = await reader.OpenEntryStreamAsync())
        {
            source.CancelOnRead = true;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await entry.ReadAsync(new byte[1], 0, 1, cancellation.Token)
            );
        }
        Assert.Equal(position, input.Position);
    }

    private sealed class CancellingInput(Stream input, CancellationTokenSource cancellation)
        : AsyncOnlyStream(input)
    {
        internal bool CancelOnRead { get; set; }

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            await Task.Yield();
            if (CancelOnRead)
            {
                cancellation.Cancel();
            }
            return await base.ReadAsync(buffer, offset, count, cancellationToken);
        }

#if NET8_0_OR_GREATER
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            await Task.Yield();
            if (CancelOnRead)
            {
                cancellation.Cancel();
            }
            return await base.ReadAsync(buffer, cancellationToken);
        }
#endif
    }

    [Fact]
    public Task Cab_NamesCrossReadAheadBoundary() =>
        AssertEntriesAsync(
            new CabTestArchive()
                .Stored("ab")
                .File(new string('a', 1000), 1)
                .File(new string('b', 1023), 1, 1)
                .Build(),
            null,
            (new string('a', 1000), "a"),
            (new string('b', 1023), "b")
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cab_StreamOwnership(bool leaveOpen)
    {
        var options = new ReaderOptions { LeaveStreamOpen = leaveOpen };
        var archive = new CabTestArchive().Stored("abc").File("a", 3);
        using var input = archive.Build();
        using (var reader = CabReader.OpenReader(input, options))
        {
            Assert.True(reader.MoveToNextEntry());
        }
        Assert.Equal(leaveOpen, input.CanRead);
        using var asyncInput = archive.Build();
        await using (var reader = await CabReader.OpenAsyncReader(asyncInput, options))
        {
            Assert.True(await reader.MoveToNextEntryAsync());
        }
        Assert.Equal(leaveOpen, asyncInput.CanRead);
    }

#if NET8_0_OR_GREATER
    [Fact]
    public void Cab_ListManyFolders_DoesNotAllocateHistoryPerFolder()
    {
        var archive = new CabTestArchive();
        for (ushort i = 0; i < 100; i++)
        {
            archive.Stored("x").File("a", 1, folder: i);
        }
        using var input = archive.Build();
        using var reader = CabReader.OpenReader(input);
        Assert.True(reader.MoveToNextEntry());
        var position = input.Position;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var count = 1;
        while (reader.MoveToNextEntry())
        {
            count++;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(100, count);
        Assert.Equal(position, input.Position);
        Assert.True(allocated < 1024 * 1024, $"Listing allocated {allocated} bytes.");
    }
#endif

    [Fact]
    public async Task Cab_SharedBlockFailure_PreservesErrorWithEntryChecksDisabled()
    {
        using var input = new CabTestArchive().Stored("ab", "cd").File("a", 4).File("b", 4).Build();
        input.GetBuffer()[input.Length - 1] ^= 1;
        await using var reader = await CabReader.OpenAsyncReader(
            input,
            new ReaderOptions { CheckCrc = false, LeaveStreamOpen = true }
        );
        Assert.True(await reader.MoveToNextEntryAsync());
        var ex = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await using var entry = await reader.OpenEntryStreamAsync();
            await entry.CopyToAsync(Stream.Null);
        });
        Assert.Contains("checksum", ex.Message);
    }

    [Fact]
    public Task Cab_LargeSharedFile_ReplaysAndAdvances()
    {
        var block = new string('a', 32768);
        var blocks = Enumerable
            .Repeat(block, CabSharedData.MemoryLimit / block.Length)
            .Append("bc")
            .ToArray();
        var expected = new string('a', CabSharedData.MemoryLimit) + "b";
        return AssertEntriesAsync(
            new CabTestArchive()
                .MsZip(blocks)
                .File("first", expected.Length)
                .File("second", expected.Length)
                .File("next", 1, expected.Length)
                .Build(),
            null,
            ("first", expected),
            ("second", expected),
            ("next", "c")
        );
    }

    [Fact]
    public Task Cab_OnlyEmptyFiles() =>
        AssertEntriesAsync(
            new CabTestArchive().Stored().File("empty", 0).Build(),
            null,
            ("empty", "")
        );

    [Fact]
    public Task Cab_BlockReserve_IsPartOfTheChecksum() =>
        AssertEntriesAsync(
            new CabTestArchive { BlockReserve = [1, 2, 3, 4, 5, 6] }
                .Stored("abcdefg")
                .File("a", 7)
                .Build(),
            null,
            ("a", "abcdefg")
        );

    [Fact]
    public Task Cab_ZeroChecksum_IsNotChecked() =>
        AssertEntriesAsync(
            new CabTestArchive { WriteChecksums = false }
                .Stored("abc")
                .File("a", 3)
                .Build(),
            null,
            ("a", "abc")
        );

    [Fact]
    public Task Cab_WrongChecksum_Throws()
    {
        var stream = new CabTestArchive().Stored("abc").File("a", 3).Build();
        stream.GetBuffer()[stream.Length - 1] ^= 1;
        return AssertThrowsAsync<InvalidFormatException>(stream);
    }

    [Theory]
    [InlineData((ushort)2)]
    [InlineData((ushort)4)]
    [InlineData((ushort)0x8001)]
    public Task Cab_MsZip_WrongBlockSize_Throws(ushort size) =>
        AssertThrowsAsync<InvalidFormatException>(
            new CabTestArchive { BlockSize = size }
                .MsZip("abc")
                .File("a", 2)
                .Build()
        );

    [Theory]
    [InlineData(new byte[] { (byte)'C', (byte)'K' })]
    [InlineData(new byte[] { (byte)'C', (byte)'K', 0x07, 0, 0 })]
    [InlineData(new byte[] { (byte)'X', (byte)'K', 0x03, 0 })]
    [InlineData(new byte[] { (byte)'C' })]
    public Task Cab_MsZip_DamagedBlock_Throws(byte[] block)
    {
        // The folder is stored, so that the block is written as it is, and is changed to MSZIP.
        var stream = new CabTestArchive().Folder(0, block).File("a", 3).Build();
        stream.GetBuffer()[36 + 6] = 1;
        return AssertThrowsAsync<InvalidFormatException>(stream);
    }

    [Fact]
    public Task Cab_FileLongerThanFolder_Throws() =>
        AssertThrowsAsync<IncompleteArchiveException>(
            new CabTestArchive().Stored("abc").File("a", 4).Build()
        );

    [Fact]
    public Task Cab_Truncated_Throws()
    {
        var stream = new CabTestArchive().Stored("abc").File("a", 3).Build();
        stream.SetLength(stream.Length - 1);
        return AssertThrowsAsync<IncompleteArchiveException>(stream);
    }

    [Fact]
    public Task Cab_MissingFolder_Throws() =>
        AssertThrowsAsync<InvalidFormatException>(
            new CabTestArchive().Stored("abc").File("a", 3, folder: 1).Build()
        );

    [Fact]
    public Task Cab_NameTooLong_Throws() =>
        AssertThrowsAsync<InvalidFormatException>(
            new CabTestArchive().Stored("abc").File(new string('a', 2000), 3).Build()
        );

    [Fact]
    public void Cab_PartlyOverlappingFiles_Throws()
    {
        using var stream = new CabTestArchive().Stored("abc").File("a", 3).File("b", 2, 1).Build();
        using var reader = CabReader.OpenReader(stream);
        Assert.True(reader.MoveToNextEntry());
        reader.WriteEntryTo(Stream.Null);
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidFormatException>(() => reader.OpenEntryStream());
    }

    [Theory]
    [InlineData(CabTestArchive.ContinuedToNext)]
    [InlineData(CabTestArchive.ContinuedFromPrevious)]
    public void Cab_SplitFile_ThrowsButOthersAreRead(ushort folder)
    {
        using var stream = new CabTestArchive { HasNextCabinet = true }
            .Stored("abcdef")
            .File("whole", 3)
            .File("split", 10, 3, folder)
            .Build();
        using var reader = ReaderFactory.OpenReader(stream);
        Assert.True(reader.MoveToNextEntry());
        using (var output = new MemoryStream())
        {
            reader.WriteEntryTo(output);
            Assert.Equal("abc", Encoding.ASCII.GetString(output.ToArray()));
        }
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("split", reader.Entry.Key);
        Assert.Throws<MultiVolumeExtractionException>(() => reader.OpenEntryStream());
        Assert.False(reader.MoveToNextEntry());
    }

    [Fact]
    public Task Cab_SplitBlock_Throws() =>
        AssertThrowsAsync<MultiVolumeExtractionException>(
            new CabTestArchive { BlockSize = 0 }
                .Stored("abc")
                .File("a", 3)
                .Build()
        );

    [Fact]
    public async Task Cab_Async_CanBeCancelled()
    {
        using var stream = new CabTestArchive().Stored("abc").File("a", 3).Build();
        await using var reader = await CabReader.OpenAsyncReader(stream);
        Assert.True(await reader.MoveToNextEntryAsync());
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await reader.WriteEntryToAsync(Stream.Null, source.Token)
        );
    }

    [Theory]
    [InlineData("MSCF\0\0\0\0", true)]
    [InlineData("MSCF\0\0\0\u0001", false)]
    [InlineData("ISc(\0\0\0\0", false)] // InstallShield uses the same extension.
    [InlineData("MSCF", false)]
    public async Task Cab_IsArchive(string start, bool expected)
    {
        var bytes = Encoding.ASCII.GetBytes(start);
        var factory = new CabFactory();
        Assert.Equal(
            expected,
            factory.IsArchive(new MemoryStream(bytes), ReaderOptions.ForExternalStream)
        );
        Assert.Equal(
            expected,
            await factory.IsArchiveAsync(new MemoryStream(bytes), ReaderOptions.ForExternalStream)
        );
    }

    /// <summary>
    /// Reads the cabinet sync and async from a stream that can't seek. Null content skips the entry.
    /// </summary>
    private static async Task AssertEntriesAsync(
        MemoryStream cabinet,
        ReaderOptions? options,
        params (string Key, string? Content)[] expected
    )
    {
        using (var reader = ReaderFactory.OpenReader(new ForwardOnlyStream(cabinet), options))
        {
            foreach (var (key, content) in expected)
            {
                Assert.True(reader.MoveToNextEntry());
                Assert.Equal(key, reader.Entry.Key);
                if (content is not null)
                {
                    using var output = new MemoryStream();
                    reader.WriteEntryTo(output);
                    Assert.Equal(content, Encoding.ASCII.GetString(output.ToArray()));
                }
            }
            Assert.False(reader.MoveToNextEntry());
        }

        cabinet.Position = 0;
        await using var asyncReader = await ReaderFactory.OpenAsyncReader(
            new ForwardOnlyStream(cabinet),
            options
        );
        foreach (var (key, content) in expected)
        {
            Assert.True(await asyncReader.MoveToNextEntryAsync());
            Assert.Equal(key, asyncReader.Entry.Key);
            if (content is not null)
            {
                using var output = new MemoryStream();
                await asyncReader.WriteEntryToAsync(output);
                Assert.Equal(content, Encoding.ASCII.GetString(output.ToArray()));
            }
        }
        Assert.False(await asyncReader.MoveToNextEntryAsync());
    }

    private static async Task AssertThrowsAsync<TException>(MemoryStream cabinet)
        where TException : Exception
    {
        using (var reader = ReaderFactory.OpenReader(new ForwardOnlyStream(cabinet)))
        {
            Assert.Throws<TException>(() =>
            {
                reader.MoveToNextEntry();
                reader.WriteEntryTo(Stream.Null);
            });
        }

        cabinet.Position = 0;
        await using var asyncReader = await ReaderFactory.OpenAsyncReader(
            new ForwardOnlyStream(cabinet)
        );
        await Assert.ThrowsAsync<TException>(async () =>
        {
            await asyncReader.MoveToNextEntryAsync();
            await asyncReader.WriteEntryToAsync(Stream.Null);
        });
    }

    private static async Task<string> ReadEntryAsync(IReader reader)
    {
        using var output = new MemoryStream();
        using var stream = reader.OpenEntryStream();
        await stream.CopyToAsync(output);
        return Encoding.ASCII.GetString(output.ToArray());
    }
}
