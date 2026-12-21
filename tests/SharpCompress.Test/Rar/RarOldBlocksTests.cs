using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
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
}
