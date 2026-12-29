using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.GZip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers.GZip;
using Xunit;

namespace SharpCompress.Test.GZip;

public class GZipWriterEncodingTests
{
    private const string Name = "日本.txt";
    private static readonly byte[] Content = { 1, 2, 3 };

    private static readonly ArchiveEncoding ShiftJis = CreateEncoding();

    [Fact]
    public async Task Writes_The_Name_With_The_Archive_Encoding()
    {
        var options = CreateOptions();

        using var output = new MemoryStream();
        using (var writer = new GZipWriter(output, options))
        {
            writer.Write(Name, new MemoryStream(Content), (DateTime?)null);
        }
        AssertName(output.ToArray());

        using var asyncOutput = new MemoryStream();
        await using (var writer = new GZipWriter(asyncOutput, options))
        {
            await writer.WriteAsync(Name, new MemoryStream(Content), (DateTime?)null);
        }
        AssertName(asyncOutput.ToArray());
    }

    [Fact]
    public void Saving_An_Archive_Keeps_The_Name_Bytes()
    {
        using var source = new MemoryStream();
        using (var archive = GZipArchive.CreateArchive())
        {
            archive.AddEntry(Name, new MemoryStream(Content));
            archive.SaveTo(source, CreateOptions());
        }

        source.Position = 0;
        using var saved = new MemoryStream();
        using (
            var archive = GZipArchive.OpenArchive(
                source,
                new ReaderOptions { ArchiveEncoding = ShiftJis }
            )
        )
        {
            archive.SaveTo(saved, CreateOptions());
        }
        AssertName(saved.ToArray());
    }

    private static GZipWriterOptions CreateOptions() =>
        new() { ArchiveEncoding = ShiftJis, LeaveStreamOpen = true };

    private static ArchiveEncoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return new ArchiveEncoding { Default = Encoding.GetEncoding("shift_jis") };
    }

    private static void AssertName(byte[] gzip)
    {
        // The name follows the ten bytes of the fixed header.
        var expected = ShiftJis.Default.GetBytes(Name + "\0");
        Assert.Equal(expected, gzip.Skip(10).Take(expected.Length));

        using var archive = GZipArchive.OpenArchive(
            new MemoryStream(gzip),
            new ReaderOptions { ArchiveEncoding = ShiftJis }
        );
        var entry = archive.Entries.Single();
        Assert.Equal(Name, entry.Key);
        using var content = new MemoryStream();
        using (var stream = entry.OpenEntryStream())
        {
            stream.CopyTo(content);
        }
        Assert.Equal(Content, content.ToArray());
    }
}
