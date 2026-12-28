using System;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test;

public class WriterFactoryTests : TestBase
{
    [Theory]
    [InlineData(ArchiveType.Zip, CompressionType.Deflate)]
    [InlineData(ArchiveType.Tar, CompressionType.None)]
    [InlineData(ArchiveType.GZip, CompressionType.GZip)]
    [InlineData(ArchiveType.SevenZip, CompressionType.LZMA2)]
    public void OpenWriter_FileInfo_Replaces_A_Longer_File(
        ArchiveType archiveType,
        CompressionType compressionType
    )
    {
        var file = new FileInfo(GetScratchPath("existing-archive"));
        File.WriteAllBytes(file.FullName, new byte[100_000]);

        using (
            var writer = WriterFactory.OpenWriter(
                file,
                archiveType,
                new WriterOptions(compressionType)
            )
        )
        {
            using var content = new MemoryStream(new byte[] { 1, 2, 3 });
            writer.Write("a.txt", content, null);
        }

        file.Refresh();
        Assert.InRange(file.Length, 1, 10_000);
    }

#if NET8_0_OR_GREATER
    [Fact]
    public void ZipWriter_OpenWriter_FileInfo_Replaces_A_Longer_File()
    {
        var file = new FileInfo(GetScratchPath("existing.zip"));
        File.WriteAllBytes(file.FullName, new byte[100_000]);

        using (ZipWriter.OpenWriter(file, new ZipWriterOptions(CompressionType.Deflate))) { }

        file.Refresh();
        Assert.InRange(file.Length, 1, 10_000);
    }
#endif

    [Fact]
    public void OpenWriter_Stream_Throws_On_Unwritable_Stream()
    {
        using var unwritable = new TestStream(new MemoryStream(), true, false, true);

        Assert.Throws<ArgumentException>(() =>
            WriterFactory.OpenWriter(unwritable, ArchiveType.Zip, WriterOptions.ForZip())
        );
    }

    [Fact]
    public async ValueTask OpenAsyncWriter_Stream_Throws_On_Unwritable_Stream()
    {
        using var unwritable = new TestStream(new MemoryStream(), true, false, true);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            WriterFactory
                .OpenAsyncWriter(unwritable, ArchiveType.Zip, WriterOptions.ForZip())
                .AsTask()
        );
    }
}
