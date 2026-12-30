using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.Compressors.ZStandard.Unsafe;
using SharpCompress.IO;
using SharpCompress.Providers;
using SharpCompress.Providers.Default;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

/// <summary>
/// The size of a streamed ZIP entry is stored after its data. Without it the decoder has to stop
/// after the last frame and leave the data that follows in the source.
/// </summary>
public class ZipZStandardDescriptorTests
{
    // More than one block.
    private static readonly byte[] Large = CreateData(140_000);

    private static byte[] CreateData(int length)
    {
        var data = new byte[length];
        new Random(length).NextBytes(data);
        return data;
    }

    private static byte[] CreateFrame(byte[] content, bool checksum = false)
    {
        using var output = new MemoryStream();
        using (var stream = new CompressionStream(output))
        {
            stream.SetParameter(ZSTD_cParameter.ZSTD_c_checksumFlag, checksum ? 1 : 0);
            stream.Write(content, 0, content.Length);
        }
        return output.ToArray();
    }

    private static byte[] CreateSkippableFrame(int length)
    {
        var frame = new byte[8 + length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, 0x184D2A5F);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), length);
        return frame;
    }

    private static async Task<byte[]> Decompress(Stream input, bool useAsync)
    {
        using var stream = new DecompressionStream(input) { StopsAfterLastFrame = true };
        using var output = new MemoryStream();
        if (useAsync)
        {
            await stream.CopyToAsync(output, 81920, CancellationToken.None);
        }
        else
        {
            stream.CopyTo(output);
        }
        return output.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Leaves_The_Data_After_The_Last_Frame(bool useAsync)
    {
        (byte[] Frames, byte[] Content)[] files =
        [
            (CreateFrame([]), []),
            (CreateFrame(Large, checksum: true), Large),
            ([.. CreateFrame(Large), .. CreateSkippableFrame(0)], Large),
            (
                [
                    .. CreateSkippableFrame(300_000),
                    .. CreateFrame(Large),
                    .. CreateSkippableFrame(1),
                    .. CreateFrame([]),
                    .. CreateFrame(Large),
                ],
                [.. Large, .. Large]
            ),
        ];
        byte[][] trailers =
        [
            [],
            [0x50, 0x4B],
            [0x50, 0x4B, 0x07, 0x08, 1, 2, 3, 4],
        ];
        foreach (var (frames, content) in files)
        {
            foreach (var trailer in trailers)
            {
                foreach (var maxReadSize in new[] { 1, int.MaxValue })
                {
                    using var input = SharpCompressStream.Create(
                        new ShortReadStream(
                            new MemoryStream([.. frames, .. trailer]),
                            maxReadSize,
                            seekable: false
                        )
                    );

                    Assert.Equal(content, await Decompress(input, useAsync));
                    using var rest = new MemoryStream();
                    input.CopyTo(rest);
                    Assert.Equal(trailer, rest.ToArray());
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejects_A_Truncated_Frame(bool useAsync)
    {
        var frame = CreateFrame(Large);
        foreach (var length in new[] { 1, 3, 4, 5, 8, 1000, 135_000, frame.Length - 1 })
        {
            using var input = SharpCompressStream.Create(new MemoryStream(frame, 0, length));
            await Assert.ThrowsAsync<IncompleteArchiveException>(() => Decompress(input, useAsync));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reading_After_Eof_Does_Not_Consume_The_Next_Frame(bool useAsync)
    {
        var next = CreateFrame([42]);
        using var input = SharpCompressStream.Create(
            new MemoryStream([.. CreateFrame([1]), .. new byte[8], .. next])
        );
        using var stream = new DecompressionStream(input) { StopsAfterLastFrame = true };
        var buffer = new byte[1];
        async Task<int> Read() =>
            useAsync
                ? await stream.ReadAsync(buffer, 0, 1, CancellationToken.None)
                : stream.Read(buffer, 0, 1);

        Assert.Equal(1, await Read());
        Assert.Equal(0, await Read());
        input.Position += 8;
        var position = input.Position;
        Assert.Equal(0, await Read());
        Assert.Equal(position, input.Position);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provider_Rejects_Trailing_Data_Regardless_Of_Input_Size(bool useAsync)
    {
        byte[] data = [.. CreateFrame(Large), 0x50, 0x4B, 0x07, 0x08, 1, 2, 3, 4];
        var provider = new ZStandardCompressionProvider();
        foreach (var size in new[] { -1, 0, data.Length })
        {
            using var input = new MemoryStream(data);
            var context = new CompressionContext { InputSize = size };
            using var stream = useAsync
                ? await provider.CreateDecompressStreamAsync(input, context, CancellationToken.None)
                : provider.CreateDecompressStream(input, context);
            if (useAsync)
            {
                await Assert.ThrowsAsync<ZstdException>(() =>
                    stream.CopyToAsync(Stream.Null, 81920, CancellationToken.None)
                );
            }
            else
            {
                Assert.Throws<ZstdException>(() => stream.CopyTo(Stream.Null));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejects_Other_Data(bool useAsync)
    {
        using var input = SharpCompressStream.Create(new MemoryStream(new byte[100]));
        await Assert.ThrowsAsync<ZstdException>(() => Decompress(input, useAsync));
    }

    [Fact]
    public void Entry_Stream_Releases_The_Decoder()
    {
        using var zip = new MemoryStream();
        using (
            var writer = new ZipWriter(
                new ForwardOnlyStream(zip),
                new ZipWriterOptions(CompressionType.ZStandard) { LeaveStreamOpen = true }
            )
        )
        {
            using var content = new MemoryStream(Large);
            writer.Write("large.bin", content, new DateTime(2024, 5, 15));
        }
        zip.Position = 0;
        using var archive = ZipArchive.OpenArchive(zip);

        var input = archive.Entries.Single().OpenEntryStream();
        var decoder = Assert.IsType<DecompressionStream>(
            Assert.IsAssignableFrom<IStreamStack>(input).GetStream<DecompressionStream>()
        );
        input.Dispose();

        Assert.Throws<ObjectDisposedException>(() =>
            decoder.GetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax)
        );
        Assert.True(zip.CanRead);
    }
}
