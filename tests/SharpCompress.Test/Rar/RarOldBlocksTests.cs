using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// Blocks of old RAR versions that hold nothing to extract must be passed over, not refused with "Unknown Rar Header".
/// Rar.old_blocks.rar: two files (rar 6.24 -ma4), with these blocks added by hand: after the first file a 0x77 block with
/// Mac OS file information and a wrong header CRC (as found in real archives), after the second one 0x77 (extended
/// attributes), 0x75 (comment) and 0x76 (authenticity information), before the end of the archive 0x79 (signature).
/// unrar 6.24 and 7.12 extract both files and report one error, the wrong CRC; with a right CRC they report none.
/// </summary>
public class RarOldBlocksTests : TestBase
{
    private static readonly string[] _names = ["first.txt", "second.txt"];

    private string Archive => Path.Combine(TEST_ARCHIVES_PATH, "Rar.old_blocks.rar");

    [Fact]
    public void Archive_Skips_Old_Blocks()
    {
        using var archive = RarArchive.OpenArchive(Archive);
        var names = new List<string?>();
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.OpenEntryStream();
            // reading to the end checks the entry's CRC
            stream.CopyTo(Stream.Null);
            names.Add(entry.Key);
        }
        Assert.Equal(_names, names);
    }

    [Fact]
    public async Task Archive_Skips_Old_Blocks_Async()
    {
        await using var archive = await RarArchive.OpenAsyncArchive(Archive);
        var names = new List<string?>();
        await foreach (var entry in archive.EntriesAsync)
        {
            using var stream = await entry.OpenEntryStreamAsync(CancellationToken.None);
            await stream.CopyToAsync(Stream.Null, 4096, CancellationToken.None);
            names.Add(entry.Key);
        }
        Assert.Equal(_names, names);
    }

    [Fact]
    public void Reader_Skips_Old_Blocks()
    {
        using var file = File.OpenRead(Archive);
        using var reader = RarReader.OpenReader(file);
        var names = new List<string?>();
        while (reader.MoveToNextEntry())
        {
            reader.WriteEntryTo(Stream.Null);
            names.Add(reader.Entry.Key);
        }
        Assert.Equal(_names, names);
    }

    // The size of a RAR4 header is an unsigned 16-bit number
    [Theory]
    [InlineData(32767)]
    [InlineData(32768)]
    [InlineData(65535)]
    public void Archive_Skips_Large_Comments(int headerSize)
    {
        using var stream = new MemoryStream(WithComment(headerSize));
        using var archive = RarArchive.OpenArchive(stream);
        Assert.Equal(_names, archive.Entries.Select(entry => entry.Key));
    }

    [Theory]
    [InlineData(32767)]
    [InlineData(32768)]
    [InlineData(65535)]
    public async Task Archive_Skips_Large_Comments_Async(int headerSize)
    {
        using var stream = new MemoryStream(WithComment(headerSize));
        await using var archive = await RarArchive.OpenAsyncArchive(stream);
        var names = new List<string?>();
        await foreach (var entry in archive.EntriesAsync)
        {
            names.Add(entry.Key);
        }
        Assert.Equal(_names, names);
    }

    // In RAR5 0x77 is an unknown block type, and without the "skip if unknown" flag it must be refused
    [Fact]
    public void Rar5_Does_Not_Skip_Old_Blocks()
    {
        using var stream = new MemoryStream(_rar5WithBlock77);
        using var archive = RarArchive.OpenArchive(stream);
        var exception = Assert.Throws<InvalidFormatException>(() => archive.Entries.Count());
        Assert.Equal("Unknown Rar Header: 119", exception.Message);
    }

    [Fact]
    public async Task Rar5_Does_Not_Skip_Old_Blocks_Async()
    {
        using var stream = new MemoryStream(_rar5WithBlock77);
        await using var archive = await RarArchive.OpenAsyncArchive(stream);
        var exception = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await foreach (var _ in archive.EntriesAsync) { }
        });
        Assert.Equal("Unknown Rar Header: 119", exception.Message);
    }

    /// <summary>
    /// Rar.old_blocks.rar with one more comment block after the first file.
    /// </summary>
    private byte[] WithComment(int headerSize)
    {
        var archive = File.ReadAllBytes(Archive);
        // the first old block, right after the first file
        const int offset = 406;
        Assert.Equal(0x77, archive[offset + 2]);

        // CRC (not verified for these blocks), type, flags, size, then the comment's own fields and its text
        var block = new byte[headerSize];
        block[2] = 0x75;
        block[5] = (byte)headerSize;
        block[6] = (byte)(headerSize >> 8);
        block.AsSpan(13).Fill((byte)' ');
        return [.. archive.Take(offset), .. block, .. archive.Skip(offset)];
    }

    // The CRCs are right
    // csharpier-ignore
    private static readonly byte[] _rar5WithBlock77 =
    [
        0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x01, 0x00, // signature
        0xc5, 0x1a, 0x33, 0x32, 0x03, 0x01, 0x00, 0x00, // main header
        0x4d, 0xe2, 0xbb, 0x9c, 0x02, 0x77, 0x00, // type 0x77 without flags
        0x19, 0xb2, 0x3a, 0x35, 0x03, 0x05, 0x00, 0x00, // end of archive
    ];
}
