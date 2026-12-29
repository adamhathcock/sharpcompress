using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives.Tar;
using SharpCompress.Readers;
using SharpCompress.Readers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarV7DirectoryTests : TestBase
{
    [Theory]
    [InlineData("dir/", 0, true)]
    [InlineData("file", 0, false)]
    [InlineData("dir/", 1, false)]
    public async Task Entry_With_Trailing_Slash_Is_A_Directory(string name, int size, bool expected)
    {
        var bytes = CreateArchive((name, new string('a', size)));

        using (var archive = TarArchive.OpenArchive(new MemoryStream(bytes)))
        {
            Assert.Equal(expected, archive.Entries.Single().IsDirectory);
        }
        await using var asyncArchive = await TarArchive.OpenAsyncArchive(new MemoryStream(bytes));
        await foreach (var entry in asyncArchive.EntriesAsync)
        {
            Assert.Equal(expected, entry.IsDirectory);
        }
    }

    [Fact]
    public void Extracts_Files_Below_V7_Directory()
    {
        var bytes = CreateArchive(("dir/", ""), ("dir/a.txt", "hi"));

        using (var reader = TarReader.OpenReader(new MemoryStream(bytes)))
        {
            reader.WriteAllToDirectory(SCRATCH_FILES_PATH);
        }

        Assert.Equal("hi", File.ReadAllText(Path.Combine(SCRATCH_FILES_PATH, "dir", "a.txt")));
    }

    private static byte[] CreateArchive(params (string Name, string Content)[] entries)
    {
        using var output = new MemoryStream();
        foreach (var (name, content) in entries)
        {
            // A V7 header: name, mode, owner, size, time, checksum. The type and magic stay zero.
            var header = new byte[512];
            Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
            Encoding.ASCII.GetBytes("0000755\00000000\00000000\0").CopyTo(header, 100);
            Encoding
                .ASCII.GetBytes(Convert.ToString(content.Length, 8).PadLeft(11, '0'))
                .CopyTo(header, 124);
            Encoding.ASCII.GetBytes("00000000000\0        ").CopyTo(header, 136);
            var checksum = Convert.ToString(header.Sum(b => b), 8).PadLeft(6, '0') + "\0 ";
            Encoding.ASCII.GetBytes(checksum).CopyTo(header, 148);
            output.Write(header, 0, header.Length);

            var data = new byte[(content.Length + 511) / 512 * 512];
            Encoding.ASCII.GetBytes(content).CopyTo(data, 0);
            output.Write(data, 0, data.Length);
        }
        output.Write(new byte[1024], 0, 1024);
        return output.ToArray();
    }
}
