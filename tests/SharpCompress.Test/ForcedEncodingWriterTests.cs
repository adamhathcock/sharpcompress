using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers;
using Xunit;

namespace SharpCompress.Test;

public class ForcedEncodingWriterTests
{
    private const string Name = "日本.txt";

    static ForcedEncodingWriterTests() =>
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Theory]
    [InlineData(ArchiveType.Zip, "shift_jis", "utf-8")]
    [InlineData(ArchiveType.Zip, "utf-8", "shift_jis")]
    [InlineData(ArchiveType.Tar, "shift_jis", "utf-8")]
    [InlineData(ArchiveType.Tar, "utf-8", "shift_jis")]
    public async Task Writers_Use_The_Forced_Encoding(
        ArchiveType type,
        string forced,
        string fallback
    )
    {
        var encoding = Create(forced, fallback);
        var expected = encoding.Forced!.GetBytes(Name);

        var sync = Write(type, encoding, Name);
        Assert.True(sync.AsSpan().IndexOf(expected) >= 0);
        Assert.Equal(Name, ReadSingleKey(sync, encoding));

        var async = await WriteAsync(type, encoding, Name);
        Assert.True(async.AsSpan().IndexOf(expected) >= 0);
        Assert.Equal(Name, ReadSingleKey(async, encoding));
    }

    [Fact]
    public async Task Tar_Measures_And_Writes_Long_Names_With_The_Same_Encoding()
    {
        // 90 bytes in Shift JIS, which fit in the name field, but 135 bytes in UTF-8.
        var name = new string('日', 45);
        var encoding = Create("shift_jis", "utf-8");

        Assert.Equal(name, ReadSingleKey(Write(ArchiveType.Tar, encoding, name), encoding));
        Assert.Equal(
            name,
            ReadSingleKey(await WriteAsync(ArchiveType.Tar, encoding, name), encoding)
        );
    }

    private static ArchiveEncoding Create(string forced, string fallback) =>
        new() { Forced = Encoding.GetEncoding(forced), Default = Encoding.GetEncoding(fallback) };

    private static WriterOptions CreateOptions(IArchiveEncoding encoding) =>
        new(CompressionType.None) { ArchiveEncoding = encoding, LeaveStreamOpen = true };

    private static byte[] Write(ArchiveType type, IArchiveEncoding encoding, string name)
    {
        using var output = new MemoryStream();
        using (var writer = WriterFactory.OpenWriter(output, type, CreateOptions(encoding)))
        {
            writer.Write(name, new MemoryStream(new byte[] { 1, 2, 3 }), (DateTime?)null);
        }
        return output.ToArray();
    }

    private static async Task<byte[]> WriteAsync(
        ArchiveType type,
        IArchiveEncoding encoding,
        string name
    )
    {
        using var output = new MemoryStream();
        await using (
            var writer = await WriterFactory.OpenAsyncWriter(output, type, CreateOptions(encoding))
        )
        {
            await writer.WriteAsync(
                name,
                new MemoryStream(new byte[] { 1, 2, 3 }),
                (DateTime?)null
            );
        }
        return output.ToArray();
    }

    private static string? ReadSingleKey(byte[] bytes, IArchiveEncoding encoding)
    {
        using var archive = ArchiveFactory.OpenArchive(
            new MemoryStream(bytes),
            new ReaderOptions { ArchiveEncoding = encoding }
        );
        return archive.Entries.Single().Key;
    }
}
