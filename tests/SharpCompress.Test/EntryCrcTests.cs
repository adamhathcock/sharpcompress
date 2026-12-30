using System.IO;
using System.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test;

public class EntryCrcTests : TestBase
{
    [Fact]
    public void Zip_Stored_Zero_Crc_Is_Available()
    {
        using var output = new MemoryStream();
        using (
            var writer = new ZipWriter(
                output,
                new ZipWriterOptions(CompressionType.Deflate) { LeaveStreamOpen = true }
            )
        )
        {
            using var empty = new MemoryStream();
            writer.Write("empty.txt", empty, modificationTime: null);
        }

        output.Position = 0;
        using (var archive = ArchiveFactory.OpenArchive(output, ReaderOptions.ForExternalStream))
        {
            Assert.Equal(0u, archive.Entries.Single().Crc);
        }
        output.Position = 0;
        using var reader = ReaderFactory.OpenReader(output, ReaderOptions.ForExternalStream);
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(0u, reader.Entry.Crc);
    }

    [Theory]
    [InlineData("Tar.tar")]
    [InlineData("Rar5.crc_blake2.rar")]
    [InlineData("Zip.deflate.WinzipAES.zip")]
    public void Entries_Without_A_Crc_Return_Null(string file)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, file);
        var options = new ReaderOptions { Password = "test" };
        using var archive = ArchiveFactory.OpenArchive(path, options);
        Assert.Null(archive.Entries.First(e => !e.IsDirectory).Crc);
        using var reader = ReaderFactory.OpenReader(path, options);
        while (reader.MoveToNextEntry())
        {
            if (!reader.Entry.IsDirectory)
            {
                Assert.Null(reader.Entry.Crc);
                return;
            }
        }
        Assert.Fail("Expected a file entry.");
    }
}
