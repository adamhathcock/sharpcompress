using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Compressors.Rar;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

public class RarCrcExtractionTests : ArchiveTests
{
    [Theory]
    [InlineData("Rar.rar")]
    [InlineData("Rar5.rar")]
    [InlineData("Rar5.crc_blake2.rar")]
    public async Task CheckCrc_False_Skips_Optional_Entry_Checks(string archiveName)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, archiveName);
        var options = new ReaderOptions { CheckCrc = false };
        using (var archive = RarArchive.OpenArchive(path, options))
        {
            var entry = CorruptFirstFileCrc(archive);
            entry.WriteTo(Stream.Null);
        }

        var token = TestContext.Current.CancellationToken;
        await using var reader = await ReaderFactory.OpenAsyncReader(path, options, token);
        while (await reader.MoveToNextEntryAsync(token) && reader.Entry.IsDirectory) { }
        Assert.IsType<RarReaderEntry>(reader.Entry).FileHeader.FileCrc.NotNull()[0] ^= 0xff;
        await reader.WriteEntryToAsync(Stream.Null, token);
    }

    [Theory]
    [InlineData("Rar.rar")]
    [InlineData("Rar5.crc_blake2.rar")]
    public void Partial_Reader_Disposal_Skips_Unread_Checksum(string archiveName)
    {
        using var reader = ReaderFactory.OpenReader(Path.Combine(TEST_ARCHIVES_PATH, archiveName));
        while (reader.MoveToNextEntry() && reader.Entry.IsDirectory) { }
        Assert.IsType<RarReaderEntry>(reader.Entry).FileHeader.FileCrc.NotNull()[0] ^= 0xff;
        using (var input = reader.OpenEntryStream())
        {
            Assert.NotEqual(-1, input.ReadByte());
        }
        Assert.True(reader.MoveToNextEntry());
    }

    [Theory]
    [InlineData("Rar.rar", false, false)]
    [InlineData("Rar.rar", true, false)]
    [InlineData("Rar5.rar", false, false)]
    [InlineData("Rar5.rar", true, false)]
    [InlineData("Rar5.crc_blake2.rar", false, false)]
    [InlineData("Rar5.crc_blake2.rar", true, false)]
    [InlineData("Rar.solid.rar", false, true)]
    [InlineData("Rar5.solid.rar", true, true)]
    public async Task Reader_Reports_Bad_Checksum_Once_And_Only_Advances_Independent_Entries(
        string archiveName,
        bool useAsync,
        bool solid
    )
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, archiveName);
        var token = TestContext.Current.CancellationToken;
        if (useAsync)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                path,
                cancellationToken: token
            );
            while (await reader.MoveToNextEntryAsync(token) && reader.Entry.IsDirectory) { }
            CorruptReaderChecksum(reader.Entry);
            await using (var entry = await reader.OpenEntryStreamAsync(token))
            {
                await Assert.ThrowsAsync<InvalidFormatException>(() =>
                    entry.CopyToAsync(Stream.Null, 8192, token)
                );
            }
            if (solid)
            {
                Assert.True(reader.Cancelled);
                await Assert.ThrowsAsync<ReaderCancelledException>(async () =>
                    await reader.MoveToNextEntryAsync(token)
                );
                return;
            }
            Assert.False(reader.Cancelled);
            Assert.True(await reader.MoveToNextEntryAsync(token));
            await reader.WriteEntryToAsync(Stream.Null, token);
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(path);
            while (reader.MoveToNextEntry() && reader.Entry.IsDirectory) { }
            CorruptReaderChecksum(reader.Entry);
            using (var entry = reader.OpenEntryStream())
            {
                Assert.Throws<InvalidFormatException>(() => entry.CopyTo(Stream.Null));
            }
            if (solid)
            {
                Assert.True(reader.Cancelled);
                Assert.Throws<ReaderCancelledException>(() => reader.MoveToNextEntry());
                return;
            }
            Assert.False(reader.Cancelled);
            Assert.True(reader.MoveToNextEntry());
            reader.WriteEntryTo(Stream.Null);
        }

        void CorruptReaderChecksum(IEntry entry)
        {
            Assert.Equal(solid, entry.IsSolid);
            Assert.IsType<RarReaderEntry>(entry).FileHeader.FileCrc.NotNull()[0] ^= 0xff;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
#if !LEGACY_DOTNET
    [InlineData(2)]
#endif
    public async Task Rar_Archive_Blake2_Empty_Read_Does_Not_Finalize_Hash(int readMode)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, "Rar5.crc_blake2.rar");
        using var expectedArchive = RarArchive.OpenArchive(path);
        var expectedEntry = expectedArchive.Entries.First(e => !e.IsDirectory);
        using var expectedInput = expectedEntry.OpenEntryStream();
        using var expected = new MemoryStream();
        expectedInput.CopyTo(expected);

        await using var archive = await RarArchive.OpenAsyncArchive(
            path,
            cancellationToken: CancellationToken.None
        );
        var entry = await archive.EntriesAsync.Where(e => !e.IsDirectory).FirstAsync();
        using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
        var buffer = new byte[4096];
        using var output = new MemoryStream();
        int read;
        do
        {
            // Empty requests before, during and after extraction must not finalize the hash.
            Assert.Equal(0, await Read(input, buffer, 0, readMode));
            read = await Read(input, buffer, buffer.Length, readMode);
            output.Write(buffer, 0, read);
        } while (read != 0);

        Assert.Equal(0, await Read(input, buffer, 0, readMode));
        Assert.Equal(expected.ToArray(), output.ToArray());
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
#if !LEGACY_DOTNET
    [InlineData(2, false)]
    [InlineData(2, true)]
#endif
    public async Task Rar5_Entry_Without_Checksum_Extracts(int readMode, bool useReader)
    {
        using var source = CreateChecksumFreeArchive();
        using var output = new MemoryStream();
        var buffer = new byte[32];
        if (useReader && readMode == 0)
        {
            using var reader = RarReader.OpenReader(source, ReaderOptions.ForExternalStream);
            Assert.True(reader.MoveToNextEntry());
            using var input = reader.OpenEntryStream();
            await Drain(input);
        }
        else if (useReader)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                source,
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
            await using var input = await reader.OpenEntryStreamAsync(CancellationToken.None);
            await Drain(input);
        }
        else
        {
            await using var archive = await RarArchive.OpenAsyncArchive(
                source,
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            var entry = (RarArchiveEntry)await archive.EntriesAsync.FirstAsync();
            Assert.Null(entry.FileHeader.FileCrc);
            using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
            await Drain(input);
        }
        Assert.Equal("hello", Encoding.UTF8.GetString(output.ToArray()));

        async Task Drain(Stream input)
        {
            Assert.Equal(0, await Read(input, buffer, 0, readMode));
            int read;
            while ((read = await Read(input, buffer, buffer.Length, readMode)) != 0)
            {
                output.Write(buffer, 0, read);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rar5_Split_Entry_Without_Final_Checksum_Extracts(bool useArchive)
    {
        using var firstVolume = CreateFirstSplitVolume();
        using var lastVolume = CreateLastSplitVolume();
        Stream[] volumes = [firstVolume, lastVolume];
        using var archive = useArchive ? RarArchive.OpenArchive(volumes) : null;
        using var reader = archive?.ExtractAllEntries() ?? RarReader.OpenReader(volumes);
        using var output = new MemoryStream();

        Assert.True(reader.MoveToNextEntry());
        var entry = reader.Entry;
        Assert.Null(entry.Crc);
        reader.WriteEntryTo(output);
        Assert.Equal("hello", Encoding.UTF8.GetString(output.ToArray()));
        Assert.Null(entry.Crc);
        Assert.False(reader.MoveToNextEntry());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rar5_Split_Entry_Without_Final_Checksum_Extracts_Async(bool useArchive)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var firstVolume = CreateFirstSplitVolume();
        using var lastVolume = CreateLastSplitVolume();
        Stream[] volumes = [firstVolume, lastVolume];
        await using var archive = useArchive
            ? await RarArchive.OpenAsyncArchive(volumes, cancellationToken: cancellationToken)
            : null;
        await using var reader = archive is not null
            ? await archive.ExtractAllEntriesAsync()
            : (IAsyncReader)RarReader.OpenReader(volumes);
        using var output = new MemoryStream();

        Assert.True(await reader.MoveToNextEntryAsync(cancellationToken));
        var entry = reader.Entry;
        Assert.Null(entry.Crc);
        await reader.WriteEntryToAsync(output, cancellationToken);
        Assert.Equal("hello", Encoding.UTF8.GetString(output.ToArray()));
        Assert.Null(entry.Crc);
        Assert.False(await reader.MoveToNextEntryAsync(cancellationToken));
    }

    private static async Task<int> Read(Stream input, byte[] buffer, int count, int readMode)
    {
        if (readMode == 0)
        {
            return input.Read(buffer, 0, count);
        }
#if !LEGACY_DOTNET
        if (readMode == 2)
        {
            return await input.ReadAsync(buffer.AsMemory(0, count), CancellationToken.None);
        }
#endif
        return await input.ReadAsync(buffer, 0, count, CancellationToken.None);
    }

    private static MemoryStream CreateChecksumFreeArchive() =>
        // Stored RAR5 file, no CRC flag or hash extra record; all vints fit in one byte.
        CreateRar5Volume([1, 0, 0], [2, 2, 5, 0, 5, 0, 0, 1, 1, (byte)'a'], "hello");

    private static MemoryStream CreateFirstSplitVolume() =>
        CreateRar5Volume(
            [1, 0, 0x05], // First volume of a solid archive.
            [2, 0x12, 2, 4, 5, 0, 0x87, 0x66, 0x25, 0xD1, 0, 1, 1, (byte)'a'],
            "he", // The non-final part stores the CRC of these packed bytes.
            moreVolumes: true
        );

    private static MemoryStream CreateLastSplitVolume() =>
        CreateRar5Volume(
            [1, 0, 0x07, 1], // Second volume of a solid archive.
            [2, 0x0A, 3, 0, 5, 0, 0, 1, 1, (byte)'a'], // No whole-file checksum.
            "llo"
        );

    private static MemoryStream CreateRar5Volume(
        byte[] archiveHeader,
        byte[] fileHeader,
        string payload,
        bool moreVolumes = false
    )
    {
        var archive = new MemoryStream();
        using var writer = new BinaryWriter(archive, Encoding.UTF8, leaveOpen: true);
        writer.Write(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x01, 0x00 });
        WriteHeader(archiveHeader);
        WriteHeader(fileHeader);
        writer.Write(Encoding.UTF8.GetBytes(payload));
        WriteHeader([5, 0, moreVolumes ? (byte)1 : (byte)0]);
        archive.Position = 0;
        return archive;

        void WriteHeader(byte[] body)
        {
            var data = new byte[body.Length + 1];
            data[0] = (byte)body.Length;
            body.CopyTo(data, 1);
            writer.Write(~RarCRC.CheckCrc(uint.MaxValue, data, 0, data.Length));
            writer.Write(data);
        }
    }

    [Theory]
    [InlineData("Rar.rar")]
    [InlineData("Rar5.rar")]
    public void Rar_Archive_WriteToFile_Throws_On_Crc_Mismatch(string archiveName)
    {
        using var archive = RarArchive.OpenArchive(Path.Combine(TEST_ARCHIVES_PATH, archiveName));
        var entry = CorruptFirstFileCrc(archive);
        var destination = Path.Combine(SCRATCH_FILES_PATH, $"{archiveName}-crc-mismatch.txt");

        Assert.Throws<InvalidFormatException>(() => entry.WriteToFile(destination));
    }

    [Theory]
    [InlineData("Rar.rar", false)]
    [InlineData("Rar5.rar", false)]
    [InlineData("Rar5.crc_blake2.rar", false)]
#if !LEGACY_DOTNET
    [InlineData("Rar.rar", true)]
    [InlineData("Rar5.rar", true)]
    [InlineData("Rar5.crc_blake2.rar", true)]
#endif
    public async Task Rar_Archive_ReadAsync_Throws_On_Crc_Mismatch(
        string archiveName,
        bool useMemory
    )
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            Path.Combine(TEST_ARCHIVES_PATH, archiveName),
            cancellationToken: CancellationToken.None
        );
        var entry = await archive.EntriesAsync.Where(e => !e.IsDirectory).FirstAsync();
        CorruptCrc((RarArchiveEntry)entry);
        using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
        var buffer = new byte[4096];

        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
#if !LEGACY_DOTNET
            if (useMemory)
            {
                while (await input.ReadAsync(buffer.AsMemory(), CancellationToken.None) != 0) { }
                return;
            }
#endif
            while (await input.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None) != 0) { }
        });
    }

    [Theory]
    [InlineData("Rar.rar")]
    [InlineData("Rar5.rar")]
    [InlineData("Rar5.crc_blake2.rar")]
    public async Task Rar_Archive_WriteToAsync_Throws_On_Crc_Mismatch(string archiveName)
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            Path.Combine(TEST_ARCHIVES_PATH, archiveName),
            cancellationToken: CancellationToken.None
        );
        var entry = await archive.EntriesAsync.Where(e => !e.IsDirectory).FirstAsync();
        CorruptCrc((RarArchiveEntry)entry);

        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await entry.WriteToAsync(Stream.Null, cancellationToken: CancellationToken.None)
        );
    }

    [Theory]
    [InlineData("Rar.rar")]
    [InlineData("Rar5.rar")]
    [InlineData("Rar5.crc_blake2.rar")]
    public async Task Checksum_Mismatch_Message_Contains_Entry_Name(string archiveName)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, archiveName);

        using (var archive = RarArchive.OpenArchive(path))
        {
            var entry = CorruptFirstFileCrc(archive);
            var ex = Assert.Throws<InvalidFormatException>(() => entry.WriteTo(Stream.Null));
            Assert.Contains(entry.Key.NotNull(), ex.Message);
        }

        await using (var archive = await RarArchive.OpenAsyncArchive(path))
        {
            var entry = (RarArchiveEntry)
                await archive.EntriesAsync.Where(e => !e.IsDirectory).FirstAsync();
            CorruptCrc(entry);
            var ex = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
                await entry.WriteToAsync(Stream.Null, cancellationToken: CancellationToken.None)
            );
            Assert.Contains(entry.Key.NotNull(), ex.Message);
        }
    }

    private static RarArchiveEntry CorruptFirstFileCrc(IArchive archive)
    {
        var entry = archive.Entries.OfType<RarArchiveEntry>().First(e => !e.IsDirectory);
        CorruptCrc(entry);
        return entry;
    }

    private static void CorruptCrc(RarArchiveEntry entry)
    {
        var crc = entry.FileHeader.FileCrc.NotNull();
        crc[0] ^= 0xFF;
    }
}
