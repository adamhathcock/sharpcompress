using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Crypto;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.SevenZip;

// The folder declares more output than its decoder produces. Copy, Deflate, BZip2, zstd and
// PPMd stop at the end of their input without an error, so the entries must be checked
// against their declared sizes.
public class SevenZipEntryLengthTests : TestBase
{
    // Copy: 4 packed bytes, the folder declares 8 (entries of 6 and 2 bytes).
    private const string Copy = "0100";
    private const string CopyData = "41424344";

    // Deflate: "ABCDEFGH", the folder declares 12 (entries of 10 and 2 bytes).
    private const string Deflate = "03040108";
    private const string DeflateData = "73747276717573F70000";

    public static TheoryData<string, string, byte, byte> ShortFolders =>
        new() { { Copy, CopyData, 8, 6 }, { Deflate, DeflateData, 12, 10 } };

    [Theory]
    [MemberData(nameof(ShortFolders))]
    public void Short_Entry_Throws_IncompleteArchiveException(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var archive = ArchiveFactory.OpenArchive(stream);
        var entries = archive.Entries.ToList();

        // The second entry alone, then both in order.
        AssertIncomplete(entries[1]);
        AssertIncomplete(entries[0]);
        AssertIncomplete(entries[1]);

        static void AssertIncomplete(IArchiveEntry entry) =>
            Assert.Throws<IncompleteArchiveException>(() =>
            {
                using var input = entry.OpenEntryStream();
                input.CopyTo(Stream.Null);
            });
    }

    [Theory]
    [MemberData(nameof(ShortFolders))]
    public async Task Short_Entry_Throws_IncompleteArchiveException_Async(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            cancellationToken: CancellationToken.None
        );
        var entries = await archive.EntriesAsync.ToListAsync();

        foreach (var entry in entries)
        {
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
            {
                using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
#if LEGACY_DOTNET
                await input.CopyToAsync(Stream.Null, 81920, CancellationToken.None);
#else
                var buffer = new byte[81920];
                while (await input.ReadAsync(buffer.AsMemory(), CancellationToken.None) > 0) { }
#endif
            });
        }
    }

    [Theory]
    [MemberData(nameof(ShortFolders))]
    public void Short_Entry_Throws_IncompleteArchiveException_Reader(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var archive = ArchiveFactory.OpenArchive(stream);
        using var reader = archive.ExtractAllEntries();
        Assert.True(reader.MoveToNextEntry());

        Assert.Throws<IncompleteArchiveException>(() =>
        {
            using var input = reader.OpenEntryStream();
            input.CopyTo(Stream.Null);
        });
    }

    [Theory]
    [MemberData(nameof(ShortFolders))]
    public void Short_Entry_Throws_IncompleteArchiveException_Reader_ReadByte(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var archive = ArchiveFactory.OpenArchive(stream);
        using var reader = archive.ExtractAllEntries();
        Assert.True(reader.MoveToNextEntry());

        Assert.Throws<IncompleteArchiveException>(() =>
        {
            using var input = reader.OpenEntryStream();
            while (input.ReadByte() >= 0) { }
        });
    }

    [Theory]
    [MemberData(nameof(ShortFolders))]
    public async Task Short_Entry_Throws_IncompleteArchiveException_Reader_Async(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            cancellationToken: CancellationToken.None
        );
        await using var reader = await archive.ExtractAllEntriesAsync();
        Assert.True(await reader.MoveToNextEntryAsync());

        await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
        {
            using var input = await reader.OpenEntryStreamAsync(CancellationToken.None);
            await input.CopyToAsync(Stream.Null, 81920, CancellationToken.None);
        });
    }

#if !LEGACY_DOTNET
    [Theory]
    [MemberData(nameof(ShortFolders))]
    public void Short_Entry_Throws_IncompleteArchiveException_Span_Read(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var archive = ArchiveFactory.OpenArchive(stream);
        using var reader = archive.ExtractAllEntries();
        Assert.True(reader.MoveToNextEntry());

        Assert.Throws<IncompleteArchiveException>(() =>
        {
            using var input = reader.OpenEntryStream();
            var buffer = new byte[64];
            while (input.Read(buffer.AsSpan()) > 0) { }
        });
    }
#endif

    [Theory]
    [MemberData(nameof(ShortFolders))]
    public void Short_Entry_Throws_IncompleteArchiveException_WriteToDirectory(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var archive = ArchiveFactory.OpenArchive(stream);

        Assert.Throws<IncompleteArchiveException>(() =>
            archive.WriteToDirectory(SCRATCH_FILES_PATH)
        );
    }

    [Theory]
    [MemberData(nameof(ShortFolders))]
    public async Task Short_Entry_Throws_IncompleteArchiveException_WriteToDirectory_Async(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            cancellationToken: CancellationToken.None
        );

        await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
            await archive.WriteToDirectoryAsync(SCRATCH_FILES_PATH)
        );
    }

    // Valid folders: the declared sizes match, and the input returns one byte per read.
    public static TheoryData<string, string, byte, byte> ValidFolders =>
        new() { { Copy, CopyData, 4, 2 }, { Deflate, DeflateData, 8, 5 } };

    [Theory]
    [MemberData(nameof(ValidFolders))]
    public void Valid_Entries_Read_Completely_From_Short_Reads(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var shortRead = new ShortReadStream(stream);
        using var archive = ArchiveFactory.OpenArchive(shortRead);

        var content = new MemoryStream();
        foreach (var entry in archive.Entries.ToList())
        {
            using var input = entry.OpenEntryStream();
            input.CopyTo(content);
        }

        Assert.Equal(
            "ABCDEFGH".Substring(0, folderSize),
            Encoding.ASCII.GetString(content.ToArray())
        );
    }

    [Theory]
    [MemberData(nameof(ValidFolders))]
    public async Task Valid_Entries_Read_Completely_From_Short_Reads_Async(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        using var stream = CreateArchive(coder, data, folderSize, firstSize);
        using var shortRead = new ShortReadStream(stream);
        using var asyncStream = new AsyncOnlyStream(shortRead, disposeStream: false);
        await using var archive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            cancellationToken: CancellationToken.None
        );

        var content = new MemoryStream();
        await foreach (var entry in archive.EntriesAsync)
        {
            using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
            await input.CopyToAsync(content, 81920, CancellationToken.None);
        }

        Assert.Equal(
            "ABCDEFGH".Substring(0, folderSize),
            Encoding.ASCII.GetString(content.ToArray())
        );
    }

    // One folder with one coder, two files "a" (firstSize bytes) and "b" (the rest).
    private static MemoryStream CreateArchive(
        string coder,
        string data,
        byte folderSize,
        byte firstSize
    )
    {
        var packedData = Hex(data);
        byte[] header =
        [
            .. Hex("0104060001"),
            0x09,
            (byte)packedData.Length,
            0x00,
            .. Hex("070B010001"),
            .. Hex(coder),
            0x0C,
            folderSize,
            0x00,
            .. Hex("080D0209"),
            firstSize,
            0x00,
            0x00,
            .. Hex("050211090061000000620000000000"),
        ];
        var crc = Crc32Stream.Compute(
            Crc32Stream.DEFAULT_POLYNOMIAL,
            Crc32Stream.DEFAULT_SEED,
            header
        );
        var stream = new MemoryStream();
        SevenZipSignatureHeaderWriter.WriteFinal(
            stream,
            (ulong)packedData.Length,
            (ulong)header.Length,
            crc
        );
        stream.Write(packedData, 0, packedData.Length);
        stream.Write(header, 0, header.Length);
        stream.Position = 0;
        return stream;
    }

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
