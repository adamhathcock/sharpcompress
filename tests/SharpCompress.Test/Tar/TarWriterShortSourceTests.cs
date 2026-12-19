using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarWriterShortSourceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Write_Throws_When_Source_Is_Shorter_Than_Size(bool useAsync)
    {
        using var output = new MemoryStream();
        using var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true));
        using var source = new MemoryStream(new byte[600]);

        if (useAsync)
        {
            await Assert.ThrowsAsync<ArchiveOperationException>(async () =>
                await writer.WriteAsync("short.bin", source, null, 1200)
            );
        }
        else
        {
            Assert.Throws<ArchiveOperationException>(() =>
                writer.Write("short.bin", source, null, 1200)
            );
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Write_Throws_When_Seekable_Source_Is_Not_At_Start(bool useAsync)
    {
        using var output = new MemoryStream();
        using var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true));
        using var source = new MemoryStream(new byte[700]);
        source.Position = 300;

        if (useAsync)
        {
            await Assert.ThrowsAsync<ArchiveOperationException>(async () =>
                await writer.WriteAsync("positioned.bin", source, null)
            );
        }
        else
        {
            Assert.Throws<ArchiveOperationException>(() =>
                writer.Write("positioned.bin", source, null)
            );
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Write_Accepts_Source_Longer_Than_Size(bool useAsync)
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true)))
        {
            using var source = new MemoryStream(new byte[700]);
            if (useAsync)
            {
                await writer.WriteAsync("long.bin", source, null, 600);
            }
            else
            {
                writer.Write("long.bin", source, null, 600);
            }
        }

        Assert.Equal(512 + 1024 + 1024, output.ToArray().Length);
    }
}
