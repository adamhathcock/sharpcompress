using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers.Rar;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// Every entry of a solid RAR archive after the first continues the decoder state left by the entry before it.
/// The Archive API can only decode such an entry right after its predecessor; otherwise it must say so instead of
/// failing inside the decoder (#714, #1361).
/// </summary>
public class RarSolidEntryOrderTests : TestBase
{
    public static TheoryData<string> SolidArchives() =>
        new()
        {
            "Rar.solid.rar",
            "Rar5.solid.rar",
            "Rar4.mixed.ppm_solid.rar",
            "Rar5.mixed.best_solid.rar",
        };

    [Theory]
    [MemberData(nameof(SolidArchives))]
    public void Opening_A_Solid_Entry_First_Throws(string archiveName)
    {
        using var archive = RarArchive.OpenArchive(Path.Combine(TEST_ARCHIVES_PATH, archiveName));
        var entry = archive.Entries.Where(e => !e.IsDirectory).Skip(1).First();
        Assert.True(entry.IsSolid);

        Assert.Throws<ExtractionException>(() => ReadAll(entry.OpenEntryStream()));
        Assert.Throws<ExtractionException>(() => entry.WriteTo(new MemoryStream()));
    }

    [Theory]
    [MemberData(nameof(SolidArchives))]
    public async Task Opening_A_Solid_Entry_First_Throws_Async(string archiveName)
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            Path.Combine(TEST_ARCHIVES_PATH, archiveName)
        );
        var entry = (await archive.EntriesAsync.Where(e => !e.IsDirectory).ToListAsync())[1];
        Assert.True(entry.IsSolid);

        await Assert.ThrowsAsync<ExtractionException>(async () =>
            await ReadAllAsync(await entry.OpenEntryStreamAsync(CancellationToken.None))
        );
        await Assert.ThrowsAsync<ExtractionException>(async () =>
            await entry.WriteToAsync(new MemoryStream(), cancellationToken: CancellationToken.None)
        );
    }

    [Theory]
    [MemberData(nameof(SolidArchives))]
    public void Skipping_Or_Repeating_A_Solid_Entry_Throws(string archiveName)
    {
        using var archive = RarArchive.OpenArchive(Path.Combine(TEST_ARCHIVES_PATH, archiveName));
        var entries = archive.Entries.Where(e => !e.IsDirectory && e.Size > 0).ToList();

        ReadAll(entries[0].OpenEntryStream());
        Assert.Throws<ExtractionException>(() => entries[2].OpenEntryStream());

        ReadAll(entries[0].OpenEntryStream());
        ReadAll(entries[1].OpenEntryStream());
        Assert.Throws<ExtractionException>(() => entries[1].OpenEntryStream());
    }

    [Theory]
    [MemberData(nameof(SolidArchives))]
    public async Task Skipping_Or_Repeating_A_Solid_Entry_Throws_Async(string archiveName)
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            Path.Combine(TEST_ARCHIVES_PATH, archiveName)
        );
        var entries = await archive
            .EntriesAsync.Where(e => !e.IsDirectory && e.Size > 0)
            .ToListAsync();

        await ReadAllAsync(await entries[0].OpenEntryStreamAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ExtractionException>(async () =>
            await entries[2].OpenEntryStreamAsync(CancellationToken.None)
        );

        await ReadAllAsync(await entries[0].OpenEntryStreamAsync(CancellationToken.None));
        await ReadAllAsync(await entries[1].OpenEntryStreamAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ExtractionException>(async () =>
            await entries[1].OpenEntryStreamAsync(CancellationToken.None)
        );
    }

    /// <summary>
    /// In order, twice: the first entry starts the solid stream again. The second time, entries without packed
    /// data are left out: they do not change the decoder state.
    /// </summary>
    [Theory]
    [MemberData(nameof(SolidArchives))]
    public void Entries_In_Order_Give_The_Reader_Content(string archiveName)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, archiveName);
        var expected = ReadWithReader(path);
        using var source = new ShortReadStream(File.OpenRead(path), maxReadSize: 4096);
        using var archive = RarArchive.OpenArchive(source);
        foreach (var openAll in new[] { true, false })
        {
            var actual = new List<(string, string)>();
            foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
            {
                actual.Add(
                    openAll || entry.CompressedSize > 0
                        ? (entry.Key!, Content(ReadAll(entry.OpenEntryStream())))
                        : (entry.Key!, "")
                );
            }
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [MemberData(nameof(SolidArchives))]
    public async Task Entries_In_Order_Give_The_Reader_Content_Async(string archiveName)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, archiveName);
        var expected = ReadWithReader(path);
        using var file = File.OpenRead(path);
        await using var archive = await RarArchive.OpenAsyncArchive(new AsyncOnlyStream(file));
        foreach (var openAll in new[] { true, false })
        {
            var actual = new List<(string, string)>();
            await foreach (var entry in archive.EntriesAsync.Where(e => !e.IsDirectory))
            {
                if (openAll || entry.CompressedSize > 0)
                {
                    var stream = await entry.OpenEntryStreamAsync(CancellationToken.None);
                    actual.Add((entry.Key!, Content(await ReadAllAsync(stream))));
                }
                else
                {
                    actual.Add((entry.Key!, ""));
                }
            }
            Assert.Equal(expected, actual);
        }
    }

    /// <summary>
    /// RAR4 stores this empty file with two bytes of PPM data, so the next entry depends on it.
    /// </summary>
    [Fact]
    public void Leaving_Out_An_Empty_Entry_With_Packed_Data_Throws()
    {
        using var archive = RarArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "Rar4.mixed.ppm_solid.rar")
        );
        var entries = archive.Entries.ToList();
        var empty = entries.Single(e => e.Key == "empty.bin");
        Assert.Equal(0, empty.Size);
        Assert.NotEqual(0, empty.CompressedSize);
        foreach (var entry in entries.TakeWhile(e => e != empty))
        {
            ReadAll(entry.OpenEntryStream());
        }

        Assert.Throws<ExtractionException>(() =>
            entries[entries.IndexOf(empty) + 1].OpenEntryStream()
        );
    }

    private static List<(string Key, string Content)> ReadWithReader(string path)
    {
        using var file = File.OpenRead(path);
        using var reader = RarReader.OpenReader(file);
        var result = new List<(string, string)>();
        while (reader.MoveToNextEntry())
        {
            if (!reader.Entry.IsDirectory)
            {
                result.Add((reader.Entry.Key!, Content(ReadAll(reader.OpenEntryStream()))));
            }
        }
        return result;
    }

    private static string Content(byte[] bytes) => System.Convert.ToBase64String(bytes);

    private static byte[] ReadAll(Stream stream)
    {
        using (stream)
        {
            using var content = new MemoryStream();
            stream.CopyTo(content);
            return content.ToArray();
        }
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using (stream)
        {
            using var content = new MemoryStream();
            await stream.CopyToAsync(content, 81920, CancellationToken.None);
            return content.ToArray();
        }
    }
}
