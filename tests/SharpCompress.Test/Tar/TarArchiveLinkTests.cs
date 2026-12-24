using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Common.Tar.Headers;
using SharpCompress.Readers;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarArchiveLinkTests
{
    private const char File = '0';
    private const char HardLink = '1';
    private const char SymLink = '2';
    private const char LongLink = 'K';
    private const char LongName = 'L';
    private const char GlobalHeader = 'g';

    // CreateEntry writes UTF-8 even when .NET Framework defaults to a Windows code page.
    private static ReaderOptions Utf8ReaderOptions =>
        new() { ArchiveEncoding = new ArchiveEncoding { Default = Encoding.UTF8 } };

    [Theory]
    [InlineData(TarHeaderWriteFormat.GNU_TAR_LONG_LINK, false)]
    [InlineData(TarHeaderWriteFormat.GNU_TAR_LONG_LINK, true)]
    [InlineData(TarHeaderWriteFormat.USTAR, false)]
    [InlineData(TarHeaderWriteFormat.USTAR, true)]
    public async Task Tar_SaveTo_Keeps_Links(TarHeaderWriteFormat format, bool useAsync)
    {
        var target100 = new string('t', 100);
        var saved = await SaveAsync(
            format,
            useAsync,
            CreateEntry("/lib/libfoo.so.1.2", File, content: "data"),
            CreateEntry("lib/libfoo.so", SymLink, "libfoo.so.1.2"),
            CreateEntry("hosts", SymLink, "/etc/hosts"),
            CreateEntry("full", SymLink, target100),
            // The writer drops the leading '/' of the file name, so the link must follow it.
            CreateEntry("hard", HardLink, "/lib/libfoo.so.1.2"),
            CreateEntry("last.txt", File, content: "last")
        );

        using var archive = TarArchive.OpenArchive(new MemoryStream(saved));
        Assert.Equal(
            new[]
            {
                ("lib/libfoo.so.1.2", null, "data"),
                ("lib/libfoo.so", "libfoo.so.1.2", ""),
                ("hosts", "/etc/hosts", ""),
                ("full", target100, ""),
                ("hard", "lib/libfoo.so.1.2", ""),
                ("last.txt", (string?)null, "last"),
            },
            archive.Entries.Select(e => (e.Key!, e.LinkTarget, ReadContent(e))).ToArray()
        );
        // Each content takes one block, so the headers are at blocks 0, 2, 3, 4, 5 and 6.
        Assert.Equal(
            new[] { SymLink, SymLink, SymLink, HardLink },
            new[] { 2, 3, 4, 5 }.Select(block => (char)saved[(block * 512) + 156]).ToArray()
        );
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    [InlineData(101, true)]
    public async Task Tar_SaveTo_Keeps_Long_Link_Targets(int nameLength, bool useAsync)
    {
        var name = new string('n', nameLength);
        // Fewer than 100 characters, but more than 100 bytes.
        var target = new string('é', 60);
        var saved = await SaveAsync(
            TarHeaderWriteFormat.GNU_TAR_LONG_LINK,
            useAsync,
            CreateEntry("long", LongLink, content: target),
            CreateEntry("long", LongName, content: name),
            CreateEntry("cut", HardLink, "cut"),
            CreateEntry("last.txt", File, content: "last")
        );

        using var archive = TarArchive.OpenArchive(new MemoryStream(saved), Utf8ReaderOptions);
        Assert.Equal(new[] { name, "last.txt" }, archive.Entries.Select(e => e.Key));
        Assert.Equal(target, archive.Entries.First().LinkTarget);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_SaveTo_Keeps_Entries_With_Data_As_Files(bool useAsync)
    {
        var saved = await SaveAsync(
            TarHeaderWriteFormat.GNU_TAR_LONG_LINK,
            useAsync,
            CreateEntry("global", GlobalHeader, content: "14 linkpath=x\n"),
            CreateEntry("file", File, content: "data"),
            CreateEntry("hard", HardLink, "file", "data"),
            CreateEntry("last.txt", File, content: "last")
        );

        using var archive = TarArchive.OpenArchive(new MemoryStream(saved));
        Assert.Equal(
            new[]
            {
                ("file", (string?)null, "data"),
                ("hard", null, "data"),
                ("last.txt", null, "last"),
            },
            archive.Entries.Select(e => (e.Key!, e.LinkTarget, ReadContent(e))).ToArray()
        );
        // The global link path must not end up in the header of the file.
        Assert.Equal(0, saved[157]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_SaveTo_Keeps_Content_Of_Links_To_Removed_Entries(bool useAsync)
    {
        var saved = await SaveAsync(
            TarHeaderWriteFormat.GNU_TAR_LONG_LINK,
            useAsync,
            new[] { "file", "symlink", "removed" },
            CreateEntry("file", File, content: "older"),
            CreateEntry("file", File, content: "old"),
            CreateEntry("hard", HardLink, "file"),
            CreateEntry("next", HardLink, "hard"),
            CreateEntry("removed", HardLink, "hard"),
            CreateEntry("chain", HardLink, "removed"),
            CreateEntry("symlink", SymLink, "target"),
            CreateEntry("hardsym", HardLink, "symlink"),
            CreateEntry("last.txt", File, content: "last")
        );

        using var archive = TarArchive.OpenArchive(new MemoryStream(saved));
        Assert.Equal(
            new[]
            {
                ("hard", (string?)null, "old"),
                ("next", "hard", ""),
                ("chain", null, "old"),
                ("hardsym", "target", ""),
                ("last.txt", null, "last"),
                ("file", null, "new"),
            },
            archive.Entries.Select(e => (e.Key!, e.LinkTarget, ReadContent(e))).ToArray()
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_SaveTo_Matches_Dot_Components_In_Removed_Hard_Link_Targets(bool useAsync)
    {
        var saved = await SaveAsync(
            TarHeaderWriteFormat.GNU_TAR_LONG_LINK,
            useAsync,
            new[] { "./file", "dir/item" },
            CreateEntry("./file", File, content: "first"),
            CreateEntry("hard", HardLink, "file"),
            CreateEntry("dir/item", File, content: "second"),
            CreateEntry("other", HardLink, "./dir/././item"),
            CreateEntry("sym", SymLink, "./file")
        );

        using var archive = TarArchive.OpenArchive(new MemoryStream(saved));
        Assert.Equal(
            new[]
            {
                ("hard", (string?)null, "first"),
                ("other", null, "second"),
                ("sym", "./file", ""),
            },
            archive.Entries.Select(e => (e.Key!, e.LinkTarget, ReadContent(e))).ToArray()
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_SaveTo_Ustar_Rejects_Long_Link_Target(bool useAsync) =>
        await Assert.ThrowsAsync<InvalidFormatException>(() =>
            SaveAsync(
                TarHeaderWriteFormat.USTAR,
                useAsync,
                CreateEntry("long", LongLink, content: new string('t', 101)),
                CreateEntry("link", SymLink, "cut")
            )
        );

    private static Task<byte[]> SaveAsync(
        TarHeaderWriteFormat format,
        bool useAsync,
        params byte[][] entries
    ) => SaveAsync(format, useAsync, Array.Empty<string>(), entries);

    // Removes the given entries, and adds "file" again with the content "new" if it was removed.
    private static async Task<byte[]> SaveAsync(
        TarHeaderWriteFormat format,
        bool useAsync,
        string[] remove,
        params byte[][] entries
    )
    {
        var added = new MemoryStream(Encoding.UTF8.GetBytes("new"));
        var source = new MemoryStream(entries.SelectMany(e => e).Concat(new byte[1024]).ToArray());
        var saved = new MemoryStream();
        var readerOptions = Utf8ReaderOptions;
        var options = new TarWriterOptions(CompressionType.None, true)
        {
            HeaderFormat = format,
            ArchiveEncoding = readerOptions.ArchiveEncoding,
        };
        if (useAsync)
        {
            await using var archive = await TarArchive.OpenAsyncArchive(source, readerOptions);
            foreach (var entry in await archive.EntriesAsync.ToListAsync())
            {
                if (remove.Contains(entry.Key))
                {
                    await archive.RemoveEntryAsync(entry);
                }
            }
            if (remove.Contains("file"))
            {
                await archive.AddEntryAsync("file", added, false, added.Length);
            }
            await archive.SaveToAsync(saved, options);
        }
        else
        {
            using var archive = TarArchive.OpenArchive(source, readerOptions);
            foreach (var entry in archive.Entries.Where(e => remove.Contains(e.Key)).ToList())
            {
                archive.RemoveEntry(entry);
            }
            if (remove.Contains("file"))
            {
                archive.AddEntry("file", added, false, added.Length);
            }
            archive.SaveTo(saved, options);
        }
        return saved.ToArray();
    }

    // TarWriter has no public way to add links, so build the source archive by hand.
    private static byte[] CreateEntry(
        string name,
        char type,
        string linkName = "",
        string content = ""
    )
    {
        var data = Encoding.UTF8.GetBytes(content);
        var entry = new byte[512 + ((data.Length + 511) / 512 * 512)];
        void Put(int offset, string value) => Encoding.UTF8.GetBytes(value).CopyTo(entry, offset);

        Put(0, name);
        Put(100, "0000755");
        Put(124, Convert.ToString(data.Length, 8).PadLeft(11, '0'));
        Put(136, "00000000000");
        Put(148, "        ");
        Put(156, type.ToString());
        Put(157, linkName);
        Put(148, Convert.ToString(entry.Take(512).Sum(b => b), 8).PadLeft(6, '0') + "\0");
        data.CopyTo(entry, 512);
        return entry;
    }

    private static string ReadContent(IArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.OpenEntryStream());
        return reader.ReadToEnd();
    }
}
