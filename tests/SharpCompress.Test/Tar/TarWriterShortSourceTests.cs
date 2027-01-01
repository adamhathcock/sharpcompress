using System.IO;
using System.Threading.Tasks;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarWriterShortSourceTests
{
#if NET8_0_OR_GREATER
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Write_Multipart_Slice_Is_Readable_By_System_Formats_Tar(bool useAsync)
    {
        using var first = new MemoryStream(new byte[] { 1, 2, 3 });
        using var second = new MemoryStream(new byte[] { 4, 5, 6 });
        using var source = new SourceStream(
            first,
            index => index == 1 ? second : null,
            ReaderOptions.ForExternalStream
        );
        source.Position = 1;

        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true)))
        {
            if (useAsync)
            {
                await writer.WriteAsync("slice.bin", source, null, 4);
            }
            else
            {
                writer.Write("slice.bin", source, null, 4);
            }
        }

        output.Position = 0;
        using var reader = new System.Formats.Tar.TarReader(output);
        var entry = reader.GetNextEntry();
        Assert.NotNull(entry);
        Assert.Equal("slice.bin", entry.Name);
        Assert.Equal(4, entry.Length);
        Assert.NotNull(entry.DataStream);
        using var data = new MemoryStream();
        entry.DataStream.CopyTo(data);
        Assert.Equal(new byte[] { 2, 3, 4, 5 }, data.ToArray());
        Assert.Null(reader.GetNextEntry());
    }
#endif

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Tar_Write_Rejects_Short_SourceStream_According_To_Volume_Mode(
        bool isVolumes,
        bool useAsync
    )
    {
        using var first = new MemoryStream(new byte[3]);
        using var second = new MemoryStream(new byte[3]);
        var requestedNextPart = false;
        using var source = new SourceStream(
            first,
            index =>
            {
                requestedNextPart = true;
                return isVolumes && index == 1 ? second : null;
            },
            ReaderOptions.ForExternalStream
        )
        {
            IsVolumes = isVolumes,
        };
        using var output = new MemoryStream();
        using var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true));
        if (useAsync)
        {
            await Assert.ThrowsAsync<ArchiveOperationException>(async () =>
                await writer.WriteAsync("short.bin", source, null, 6)
            );
        }
        else
        {
            Assert.Throws<ArchiveOperationException>(() =>
                writer.Write("short.bin", source, null, 6)
            );
        }

        if (isVolumes)
        {
            // A second volume exists, but this write must stay within the first.
            Assert.False(requestedNextPart);
            Assert.Equal(0, source.Position);
            Assert.Equal(0, output.Length);
        }
        else
        {
            // Only the copy can discover that the next part is missing.
            Assert.True(requestedNextPart);
            Assert.Equal(first.Length, source.Position);
            Assert.Equal(512 + first.Length, output.Length);
        }
    }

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
    [InlineData(0, 1200L, false)]
    [InlineData(0, 1200L, true)]
    [InlineData(300, 700L, false)]
    [InlineData(300, 700L, true)]
    [InlineData(300, null, false)]
    [InlineData(300, null, true)]
    public async Task Tar_Write_Rejects_Short_Seekable_Source_Before_The_Header(
        int position,
        long? size,
        bool useAsync
    )
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true)))
        {
            using var source = new MemoryStream(new byte[700]);
            source.Position = position;
            if (useAsync)
            {
                await Assert.ThrowsAsync<ArchiveOperationException>(async () =>
                    await writer.WriteAsync("short.bin", source, null, size)
                );
            }
            else
            {
                Assert.Throws<ArchiveOperationException>(() =>
                    writer.Write("short.bin", source, null, size)
                );
            }
            Assert.Equal(0, output.Length);
            Assert.Equal(position, source.Position);

            writer.Write("next.bin", source, null, 700 - position);
        }

        output.Position = 0;
        using var archive = TarArchive.OpenArchive(output);
        var entry = Assert.Single(archive.Entries);
        Assert.Equal("next.bin", entry.Key);
        Assert.Equal(700 - position, entry.Size);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Write_Throws_When_Forward_Only_Source_Ends_Early(bool useAsync)
    {
        using var output = new MemoryStream();
        using var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true));
        using var source = new ForwardOnlyStream(new MemoryStream(new byte[600]));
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
        // The header is already written, so the caller must discard the output.
        Assert.Equal(512 + 600, output.Length);
    }

    [Fact]
    public void Tar_Write_Accepts_A_Buffered_Source()
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true)))
        {
            using var source = SharpCompressStream.Create(
                new ForwardOnlyStream(new MemoryStream(new byte[300_000]))
            );
            writer.Write("buffered.bin", source, null, 300_000);
        }

        output.Position = 0;
        using var archive = TarArchive.OpenArchive(output);
        Assert.Equal(300_000, Assert.Single(archive.Entries).Size);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Write_Reads_Parts_Discovered_During_Copy(bool useAsync)
    {
        using var first = new MemoryStream(new byte[] { 1, 2, 3 });
        using var second = new MemoryStream(new byte[] { 4, 5, 6 });
        using var source = new SourceStream(
            first,
            index => index == 1 ? second : null,
            ReaderOptions.ForExternalStream
        );
        Assert.Equal(3, source.Length);

        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true)))
        {
            if (useAsync)
            {
                await writer.WriteAsync("parts.bin", source, null, 6);
            }
            else
            {
                writer.Write("parts.bin", source, null, 6);
            }
        }

        output.Position = 0;
        using var archive = TarArchive.OpenArchive(output);
        using var payload = Assert.Single(archive.Entries).OpenEntryStream();
        using var data = new MemoryStream();
        payload.CopyTo(data);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, data.ToArray());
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
