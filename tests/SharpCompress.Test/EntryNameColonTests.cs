using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Tar;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers;
using SharpCompress.Writers.Tar;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test;

public class EntryNameColonTests
{
    private static readonly string[] Names =
    {
        "logs/12:30.txt",
        "a/b:c/d.txt",
        "notes:1.txt",
        "C:\\dir\\x.txt",
        "c:/y.txt",
        "/C:/dir/x.txt",
        @"\\d:\logs\12:30.txt",
    };

    private static readonly string[] Expected =
    {
        "logs/12:30.txt",
        "a/b:c/d.txt",
        "notes:1.txt",
        "dir/x.txt",
        "y.txt",
        "dir/x.txt",
        "logs/12:30.txt",
    };

    [Theory]
    [InlineData(ArchiveType.Tar, false)]
    [InlineData(ArchiveType.Tar, true)]
    [InlineData(ArchiveType.Zip, false)]
    [InlineData(ArchiveType.Zip, true)]
    public async Task Writer_Removes_Only_Drive_Prefix(ArchiveType type, bool useAsync)
    {
        using var output = new MemoryStream();
        var options = new WriterOptions(
            type == ArchiveType.Zip ? CompressionType.Deflate : CompressionType.None
        )
        {
            LeaveStreamOpen = true,
        };

        if (useAsync)
        {
            await using var writer = await WriterFactory.OpenAsyncWriter(output, type, options);
            foreach (var name in Names)
            {
                await writer.WriteAsync(name, new MemoryStream(new byte[] { 1 }), null);
            }
        }
        else
        {
            using var writer = WriterFactory.OpenWriter(output, type, options);
            foreach (var name in Names)
            {
                writer.Write(name, new MemoryStream(new byte[] { 1 }), null);
            }
        }

        output.Position = 0;
        Assert.Equal(Expected, ReadKeys(output));
    }

    [Theory]
    [InlineData(ArchiveType.Tar)]
    [InlineData(ArchiveType.Zip)]
    public void Archive_Keeps_Colon_Entry_Names(ArchiveType type)
    {
        using var output = new MemoryStream();
        if (type == ArchiveType.Tar)
        {
            using var archive = TarArchive.CreateArchive();
            AddEntries(archive);
            archive.SaveTo(output, new TarWriterOptions(CompressionType.None, true));
        }
        else
        {
            using var archive = ZipArchive.CreateArchive();
            AddEntries(archive);
            archive.SaveTo(output, new ZipWriterOptions(CompressionType.Deflate));
        }

        output.Position = 0;
        Assert.Equal(new[] { "dir/a:1.txt", "dir/b:1.txt" }, ReadKeys(output));
    }

    private static void AddEntries(IWritableArchive archive)
    {
        // Both names used to normalize to "1.txt" and were rejected as duplicates.
        archive.AddEntry("dir/a:1.txt", new MemoryStream(new byte[] { 1 }), true);
        archive.AddEntry("dir/b:1.txt", new MemoryStream(new byte[] { 2 }), true);
    }

    private static List<string> ReadKeys(Stream stream)
    {
        var keys = new List<string>();
        using var reader = ReaderFactory.OpenReader(stream);
        while (reader.MoveToNextEntry())
        {
            keys.Add(reader.Entry.Key!);
        }
        return keys;
    }
}
