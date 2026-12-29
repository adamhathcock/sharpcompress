using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipLongFieldTests
{
    // The ZIP headers store the length of names and comments in 16 bits.
    private static readonly string Longest = new('é', ushort.MaxValue / 2);
    private static readonly string TooLong = Longest + "ab";

    [Fact]
    public async Task Too_Long_Name_Or_Comment_Is_Rejected()
    {
        foreach (var (name, comment) in new[] { (TooLong, ""), ("a.txt", TooLong) })
        {
            var options = new ZipWriterEntryOptions { EntryComment = comment };
            using var output = new MemoryStream();
            await using (var writer = new ZipWriter(output, Options))
            {
                writer.Write("first.txt", new MemoryStream(new byte[3]), DateTime.Now);
                Assert.Throws<ArgumentException>(() =>
                    writer.Write(name, new MemoryStream(new byte[3]), options)
                );
                await Assert.ThrowsAsync<ArgumentException>(async () =>
                    await writer.WriteAsync(name, new MemoryStream(new byte[3]), options)
                );
                writer.Write("last.txt", new MemoryStream(new byte[3]), DateTime.Now);
            }

            // Nothing of the rejected entry was written, so the archive stays valid.
            output.Position = 0;
            using var archive = ZipArchive.OpenArchive(output);
            Assert.Equal(new[] { "first.txt", "last.txt" }, archive.Entries.Select(e => e.Key));
        }
    }

    [Fact]
    public async Task Too_Long_Directory_Name_Is_Rejected()
    {
        using var writer = new ZipWriter(new MemoryStream(), Options);
        Assert.Throws<ArgumentException>(() => writer.WriteDirectory(TooLong, DateTime.Now));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await writer.WriteDirectoryAsync(TooLong, DateTime.Now)
        );
    }

    [Fact]
    public void Too_Long_Archive_Comment_Is_Rejected() =>
        Assert.Throws<ArgumentException>(() =>
            new ZipWriter(new MemoryStream(), Options with { ArchiveComment = TooLong })
        );

    [Fact]
    public void Longest_Name_And_Comments_Can_Be_Read()
    {
        using var output = new MemoryStream();
        using (var writer = new ZipWriter(output, Options with { ArchiveComment = Longest }))
        {
            writer.Write(
                Longest,
                new MemoryStream(new byte[3]),
                new ZipWriterEntryOptions { EntryComment = Longest }
            );
        }

        output.Position = 0;
        using var archive = ZipArchive.OpenArchive(output);
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(Longest, entry.Key);
        Assert.Equal(Longest, ((SharpCompress.Common.Zip.ZipEntry)entry).Comment);
    }

    // The default encoding of .NET Framework is the ANSI code page.
    private static ZipWriterOptions Options =>
        new(CompressionType.Deflate)
        {
            LeaveStreamOpen = true,
            ArchiveEncoding = new ArchiveEncoding { Default = Encoding.UTF8 },
        };
}
