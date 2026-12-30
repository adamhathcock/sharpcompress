using System.IO;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// A RAR5 header can omit the CRC, as RAR 7 does for directories. <see cref="IEntry.Crc"/> is 0
/// then, as for the directories of other formats.
/// </summary>
public class RarMissingCrcTests
{
    private const long FileCrc = 0x3610A686;

    [Fact]
    public void Archive_Crc_Is_Zero_When_The_Header_Has_None()
    {
        using var archive = RarArchive.OpenArchive(new MemoryStream(_directoryWithFile));
        foreach (var entry in archive.Entries)
        {
            Assert.Equal(entry.IsDirectory ? 0 : FileCrc, entry.Crc);
        }
        var directory = Assert.Single(archive.Entries, entry => entry.IsDirectory);
        Assert.EndsWith("CRC: 0", directory.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reader_Crc_Is_Zero_When_The_Header_Has_None(bool async)
    {
        var directories = 0;
        void Check(IEntry entry)
        {
            Assert.Equal(entry.IsDirectory ? 0 : FileCrc, entry.Crc);
            directories += entry.IsDirectory ? 1 : 0;
        }

        if (async)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(new MemoryStream(_directoryWithFile))
            );
            while (await reader.MoveToNextEntryAsync())
            {
                Check(reader.Entry);
            }
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(new MemoryStream(_directoryWithFile));
            while (reader.MoveToNextEntry())
            {
                Check(reader.Entry);
            }
        }
        Assert.Equal(1, directories);
    }

    // Made by RAR 7.13: rar a -r -m0 -ma5 dir.rar dir (dir/file.txt contains "hello")
    // csharpier-ignore
    private static readonly byte[] _directoryWithFile =
    [
        0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x01, 0x00, 0x33, 0x92, 0xb5, 0xe5,
        0x0a, 0x01, 0x05, 0x06, 0x00, 0x05, 0x01, 0x01, 0x80, 0x80, 0x00, 0xfe,
        0x24, 0xfb, 0x60, 0x20, 0x02, 0x02, 0x85, 0x00, 0x06, 0x85, 0x00, 0x20,
        0xd0, 0xb6, 0x0b, 0x5e, 0x86, 0xa6, 0x10, 0x36, 0x80, 0x00, 0x00, 0x0c,
        0x64, 0x69, 0x72, 0x2f, 0x66, 0x69, 0x6c, 0x65, 0x2e, 0x74, 0x78, 0x74,
        0x68, 0x65, 0x6c, 0x6c, 0x6f, 0xc5, 0xd2, 0x08, 0x14, 0x11, 0x02, 0x02,
        0x00, 0x03, 0x00, 0x10, 0xd0, 0xb6, 0x0b, 0x5e, 0x80, 0x00, 0x00, 0x03,
        0x64, 0x69, 0x72, 0x1d, 0x77, 0x56, 0x51, 0x03, 0x05, 0x04, 0x00,
    ];
}
