using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Compressors.Rar;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// RAR5 stores symbolic links, hard links (rar -oh) and identical files (rar -oi) as entries
/// without data that name their target.
/// </summary>
public class RarRedirectTests : TestBase
{
    private const int UnixSymlink = 1;
    private const int WindowsSymlink = 2;
    private const int Junction = 3;
    private const int HardLink = 4;
    private const int FileCopy = 5;

    private const string Content = "shared content";

    private static readonly string[] _keys =
    [
        "data.txt",
        "sub/copy.txt",
        "hard.txt",
        "link.txt",
        "dirlink",
        "last.txt",
    ];

    [Fact]
    public void Reader_Moves_Past_Entries_Without_Data()
    {
        using var reader = ReaderFactory.OpenReader(CreateArchive());
        var keys = new List<string>();
        while (reader.MoveToNextEntry())
        {
            keys.Add(Normalize(reader.Entry.Key));
        }
        Assert.Equal(_keys, keys);
    }

    [Fact]
    public async Task Reader_Moves_Past_Entries_Without_Data_Async()
    {
        await using var reader = await ReaderFactory.OpenAsyncReader(
            new AsyncOnlyStream(CreateArchive())
        );
        var keys = new List<string>();
        while (await reader.MoveToNextEntryAsync())
        {
            keys.Add(Normalize(reader.Entry.Key));
        }
        Assert.Equal(_keys, keys);
    }

    [Fact]
    public void Archive_Opens_The_Content_Of_The_Target()
    {
        using var archive = RarArchive.OpenArchive(CreateArchive());
        foreach (var key in new[] { "sub/copy.txt", "hard.txt" })
        {
            var entry = archive.Entries.Single(e => Normalize(e.Key) == key);
            using var output = new MemoryStream();
            entry.WriteTo(output);
            Assert.Equal(Content, Encoding.ASCII.GetString(output.ToArray()));
            Assert.Equal(output.Length, entry.Size);
            Assert.Null(entry.LinkTarget);
        }
    }

    [Fact]
    public async Task Archive_Opens_The_Content_Of_The_Target_Async()
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            new AsyncOnlyStream(CreateArchive())
        );
        var found = 0;
        await foreach (var entry in archive.EntriesAsync)
        {
            if (Normalize(entry.Key) is "sub/copy.txt" or "hard.txt")
            {
                using var output = new MemoryStream();
                await entry.WriteToAsync(output);
                Assert.Equal(Content, Encoding.ASCII.GetString(output.ToArray()));
                found++;
            }
        }
        Assert.Equal(2, found);
    }

    [Fact]
    public void Archive_Uses_The_Last_Entry_With_The_Target_Name_Before_The_Reference()
    {
        using var stream = CreateArchive(writer =>
        {
            WriteFile(writer, "a.txt", "old");
            WriteFile(writer, "a.txt", "new");
            WriteRedirect(writer, "b.txt", FileCopy, "a.txt", 3);
            WriteRedirect(writer, "c.txt", HardLink, "b.txt", 3);
            WriteFile(writer, "a.txt", "newer");
        });
        using var archive = RarArchive.OpenArchive(stream);
        Assert.Equal(
            ["old", "new", "new", "new", "newer"],
            archive.Entries.Select(entry =>
            {
                using var output = new MemoryStream();
                entry.WriteTo(output);
                return Encoding.ASCII.GetString(output.ToArray());
            })
        );
    }

    [Theory]
    [InlineData("missing.txt")]
    [InlineData("reference.txt")]
    [InlineData("later.txt")]
    public void Archive_Throws_When_The_Target_Is_Not_Before_The_Reference(string target)
    {
        using var stream = CreateArchive(writer =>
        {
            WriteRedirect(writer, "reference.txt", FileCopy, target, 5);
            WriteFile(writer, "later.txt", "later");
        });
        using var archive = RarArchive.OpenArchive(stream);
        var entry = archive.Entries.First();
        Assert.Throws<InvalidFormatException>(() => entry.OpenEntryStream());
    }

    [Fact]
    public void Solid_Archive_Reads_The_Entries_After_A_Reference()
    {
        using var archive = RarArchive.OpenArchive(CreateSolidArchive());
        var contents = new List<string>();
        foreach (var entry in archive.Entries)
        {
            using var output = new MemoryStream();
            if (entry.Key == "copy.txt")
            {
                Assert.Throws<ArchiveOperationException>(() => entry.WriteTo(output));
                continue;
            }
            entry.WriteTo(output);
            contents.Add(Encoding.ASCII.GetString(output.ToArray()));
        }
        Assert.Equal(3, contents.Count);
        Assert.Equal(contents[1] + "end", contents[2]);
    }

    [Fact]
    public async Task Solid_Archive_Reads_The_Entries_After_A_Reference_Async()
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            new AsyncOnlyStream(CreateSolidArchive())
        );
        var contents = new List<string>();
        await foreach (var entry in archive.EntriesAsync)
        {
            using var output = new MemoryStream();
            if (entry.Key == "copy.txt")
            {
                await Assert.ThrowsAsync<ArchiveOperationException>(async () =>
                    await entry.WriteToAsync(output)
                );
                continue;
            }
            await entry.WriteToAsync(output);
            contents.Add(Encoding.ASCII.GetString(output.ToArray()));
        }
        Assert.Equal(3, contents.Count);
        Assert.Equal(contents[1] + "end", contents[2]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteToDirectory_Extracts_References_And_Skips_Symbolic_Links(bool async)
    {
        if (async)
        {
            await using var archive = await ArchiveFactory.OpenAsyncArchive(
                new AsyncOnlyStream(CreateArchive())
            );
            await archive.WriteToDirectoryAsync(SCRATCH_FILES_PATH);
        }
        else
        {
            using var archive = ArchiveFactory.OpenArchive(CreateArchive());
            archive.WriteToDirectory(SCRATCH_FILES_PATH);
        }

        Assert.Equal(Content, File.ReadAllText(Path.Combine(SCRATCH_FILES_PATH, "data.txt")));
        Assert.Equal(
            Content,
            File.ReadAllText(Path.Combine(SCRATCH_FILES_PATH, "sub", "copy.txt"))
        );
        Assert.Equal(Content, File.ReadAllText(Path.Combine(SCRATCH_FILES_PATH, "hard.txt")));
        Assert.Equal("last", File.ReadAllText(Path.Combine(SCRATCH_FILES_PATH, "last.txt")));
        Assert.False(File.Exists(Path.Combine(SCRATCH_FILES_PATH, "link.txt")));
        Assert.False(Directory.Exists(Path.Combine(SCRATCH_FILES_PATH, "dirlink")));
    }

    [Theory]
    [InlineData(UnixSymlink)]
    [InlineData(WindowsSymlink)]
    [InlineData(Junction)]
    public void Reader_Passes_Symbolic_Links_To_The_Handler(int type)
    {
        using var stream = CreateArchive(writer =>
        {
            WriteFile(writer, "data.txt", Content);
            WriteRedirect(writer, "link", type, "data.txt", 0, type == Junction);
            WriteFile(writer, "last.txt", "last");
        });
        var links = new List<(string Name, string Target)>();
        using var reader = ReaderFactory.OpenReader(stream);
        reader.WriteAllToDirectory(
            SCRATCH_FILES_PATH,
            new ExtractionOptions
            {
                SymbolicLinkHandler = (source, target) =>
                    links.Add((Path.GetFileName(source), target)),
            }
        );

        Assert.Equal([("link", "data.txt")], links);
        Assert.Equal("last", File.ReadAllText(Path.Combine(SCRATCH_FILES_PATH, "last.txt")));
    }

    // Made by RAR 7.13: rar a -s -ds -oi:1 s.rar a.txt b.txt copy.txt last.txt. copy.txt is a
    // reference to a.txt. last.txt has the text of b.txt with "end" after it, so its data needs the
    // window with b.txt.
    private static MemoryStream CreateSolidArchive() =>
        new(
            Convert.FromBase64String(
                "UmFyIRoHAQAJ78hvCwEFBwQGAQGAgIAAHwlx7xUCAtsABM8BIGGYFg+AGwAFYS50eHTFx1g1VCND"
                    + "+EPvKK2hG2MBlPSPUtSikSmy/0hkQpw1aOhNo34hZn8qXOBhwEZn/9ffpbXb5v9012830l25gk0g"
                    + "VgspiakZKKDhnXBUAUBotDmro5MyirpFcSuILav0ShUCAqwABN0BILbebmDAGwAFYi50eHRHNCne"
                    + "/f368cYIDWk4nZ+DNCBSf0y98LLvpM/7mAHhfk7JlRPJR7rYclrzGqXCGnwjAgMKgAAEzwEgAAAA"
                    + "AMAAAAhjb3B5LnR4dAkFBQAFYS50eHTfGF1IGAICiAAE4AEgvRWedMAbAAhsYXN0LnR4dEAfBet5"
                    + "+7gAHXdWUQMFBAA="
            )
        );

    // Entry names use the separator of the system that reads the archive.
    private static string Normalize(string? key) => key!.Replace('\\', '/');

    private static MemoryStream CreateArchive() =>
        CreateArchive(writer =>
        {
            WriteFile(writer, "data.txt", Content);
            WriteRedirect(writer, "sub/copy.txt", FileCopy, "data.txt", Content.Length);
            WriteRedirect(writer, "hard.txt", HardLink, "data.txt", Content.Length);
            WriteRedirect(writer, "link.txt", UnixSymlink, "data.txt", 0);
            WriteRedirect(writer, "dirlink", WindowsSymlink, "sub", 0, isDirectory: true);
            WriteFile(writer, "last.txt", "last");
        });

    private static MemoryStream CreateArchive(Action<BinaryWriter> writeEntries)
    {
        var archive = new MemoryStream();
        using var writer = new BinaryWriter(archive, Encoding.UTF8, leaveOpen: true);
        writer.Write(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x01, 0x00 });
        WriteHeader(writer, [1, 0, 0]);
        writeEntries(writer);
        WriteHeader(writer, [5, 0, 0]);
        archive.Position = 0;
        return archive;
    }

    private static void WriteFile(BinaryWriter writer, string name, string content)
    {
        var data = Encoding.ASCII.GetBytes(content);
        using var body = new MemoryStream();
        using var header = new BinaryWriter(body);
        // Type, flags (data area), packed size, file flags (CRC32), size, attributes
        WriteVInts(header, 2, 2, data.Length, 4, data.Length, 0);
        header.Write(~RarCRC.CheckCrc(uint.MaxValue, data, 0, data.Length));
        // Compression (stored), host system, name
        WriteVInts(header, 0, 0, name.Length);
        header.Write(Encoding.ASCII.GetBytes(name));
        WriteHeader(writer, body.ToArray());
        writer.Write(data);
    }

    // The same fields as RAR 7 writes: a CRC of 0 and an empty data area for a file, no CRC for
    // a directory.
    private static void WriteRedirect(
        BinaryWriter writer,
        string name,
        int type,
        string target,
        int size,
        bool isDirectory = false
    )
    {
        using var body = new MemoryStream();
        using var header = new BinaryWriter(body);
        // Record type 5, redirection type, flags, target
        var extraSize = 4 + target.Length;
        WriteVInts(header, 2, 3, extraSize + 1, 0, isDirectory ? 1 : 4, size, 0);
        if (!isDirectory)
        {
            header.Write(0);
        }
        WriteVInts(header, 0, 0, name.Length);
        header.Write(Encoding.ASCII.GetBytes(name));
        WriteVInts(header, extraSize, 5, type, isDirectory ? 1 : 0, target.Length);
        header.Write(Encoding.ASCII.GetBytes(target));
        WriteHeader(writer, body.ToArray());
    }

    private static void WriteHeader(BinaryWriter writer, byte[] body)
    {
        using var bytes = new MemoryStream();
        using var header = new BinaryWriter(bytes);
        WriteVInts(header, body.Length);
        header.Write(body);
        var data = bytes.ToArray();
        writer.Write(~RarCRC.CheckCrc(uint.MaxValue, data, 0, data.Length));
        writer.Write(data);
    }

    private static void WriteVInts(BinaryWriter writer, params int[] values)
    {
        foreach (var value in values)
        {
            var remaining = value;
            while (remaining >= 0x80)
            {
                writer.Write((byte)((remaining & 0x7f) | 0x80));
                remaining >>= 7;
            }
            writer.Write((byte)remaining);
        }
    }
}
