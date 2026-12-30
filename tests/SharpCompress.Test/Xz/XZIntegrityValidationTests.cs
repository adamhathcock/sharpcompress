using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.Xz;
using Xunit;

namespace SharpCompress.Test.Xz;

public class XzIntegrityValidationTests
{
    [Fact]
    public async Task Async_Index_Records_Consume_Only_Their_Own_Integer_Bytes()
    {
        using var input = new MemoryStream([0x81, 0x01, 0x80, 0x80, 0x01, 5, 0, 42]);
        using var reader = new BinaryReader(input);
        var first = await XZIndexRecord.FromBinaryReaderAsync(reader);
        Assert.Equal(129UL, first.UnpaddedSize);
        Assert.Equal(16384UL, first.UncompressedSize);
        var second = await XZIndexRecord.FromBinaryReaderAsync(reader);
        Assert.Equal(5UL, second.UnpaddedSize);
        Assert.Equal(0UL, second.UncompressedSize);
        Assert.Equal(42, input.ReadByte());
    }

    [Theory]
    [InlineData(0x3FFFFFFEL, (1L << 32) - 4)]
    [InlineData(0x3FFFFFFFL, 1L << 32)]
    [InlineData(0xFFFFFFFFL, 1L << 34)]
    public async Task Footer_Decodes_Large_Backward_Size(long stored, long expected)
    {
        // Encode just the footer so the test doesn't need a multi-gigabyte Index.
        var fields = new byte[6];
        BinaryPrimitives.WriteUInt32LittleEndian(fields, (uint)stored);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Crc32.Compute(fields));
        writer.Write(fields);
        writer.Write((byte)'Y');
        writer.Write((byte)'Z');

        stream.Position = 0;
        Assert.Equal(expected, XZFooter.FromStream(stream).BackwardSize);
        stream.Position = 0;
        Assert.Equal(expected, (await XZFooter.FromStreamAsync(stream)).BackwardSize);
    }

    [Theory]
    [InlineData(1L << 31, 0)]
    [InlineData((1L << 31) + 1, 3)]
    [InlineData((1L << 31) + 2, 2)]
    [InlineData((1L << 31) + 3, 1)]
    public void Index_Padding_Uses_Full_Size(long size, int expected) =>
        Assert.Equal(expected, XZIndex.GetPaddingSize(size));

    // Files from xz-utils tests/files (0BSD). Every bad-* file must be rejected.
    public static TheoryData<string, string> BadFiles =>
        new()
        {
            { "bad-0-backward_size.xz", "/Td6WFoAAAFpIt42AAAAABzfRCE1kcXGAAAAAAABWVo=" },
            { "bad-0-nonempty_index.xz", "/Td6WFoAAAFpIt42AAEAACu1hiCQQpkNAQAAAAABWVo=" },
            {
                "bad-1-stream_flags-1.xz",
                "/Td6WFoAAAFpIt42AgAhAQgAAADYDyMTAQAFSGVsbG8KAgAGV29ybGQhCgBDo6IVAAEkDTAo368qE5CUAQAAAAACWVo="
            },
            {
                "bad-2-index-1.xz",
                "/Td6WFoAAAFpIt42AgAhAQgAAADYDyMTAQAFSGVsbG8KAAAAFjWWMQIAIQEIAAAA2A8jEwEABldvcmxkIQoAAN3RylMAAhsGGgcAAMZoBy4+MA2LAgAAAAABWVo="
            },
            {
                "bad-2-index-2.xz",
                "/Td6WFoAAAFpIt42AgAhAQgAAADYDyMTAQAFSGVsbG8KAAAAFjWWMQIAIQEIAAAA2A8jEwEABldvcmxkIQoAAN3RylMAAhoNGwAAAJL7eC8+MA2LAgAAAAABWVo="
            },
            {
                "bad-2-index-4.xz",
                "/Td6WFoAAAFpIt42AgAhAQgAAADYDyMTAQAFSGVsbG8KAAAAFjWWMQIAIQEIAAAA2A8jEwEABldvcmxkIQoAAN3RylMAAhoGGwcAAAbc51w+MA2LAgAAAAABWVo="
            },
            {
                "bad-2-index-5.xz",
                "/Td6WFoAAAFpIt42AgAhAQgAAADYDyMTAQAFSGVsbG8KAAAAFjWWMQIAIQEIAAAA2A8jEwEABldvcmxkIQoAAN3RylMAAjUGAAcAAHu7BSw+MA2LAgAAAAABWVo="
            },
            {
                "bad-1-index-huge-uncomp.xz",
                "/Td6WFoAAAD/EtlBAgAhAQgAAADYDyMTAQAFSGVsbG8KAgAGV29ybGQhCgAAASDWqtWq1arVqlVpyIJPDdNWNwMAAAAAAFla"
            },
            {
                "bad-3-index-uncomp-overflow.xz",
                "/Td6WFoAAAFpIt42AgAhAQwAAACPmEGcAQAFSGVsbG8KAAAAFjWWMQIAIQEMAAAAj5hBnAEABFdvcmxkAAAAAEc+tvsCACEBDAAAAI+YQZwBAAEhCgAAAALuky0AAxr//////////38Z//////////9/FgIyic40KHKcEAYAAAAAAVla"
            },
            {
                "bad-1-block_header-4.xz",
                "/Td6WFoAAAFpIt42BED//////////38hAQgAAGPiOnABAAxIZWxsbwpXb3JsZCEKAAAAAEOjohUAASkNfVZxGpBCmQ0BAAAAAAFZWg=="
            },
            {
                "bad-1-block_header-5.xz",
                "/Td6WFoAAAFpIt42A8AADSEBCAAAAAAAqTRVIwEADEhlbGxvCldvcmxkIQoAAAAAQ6OiFQABJQ1xGcS2kEKZDQEAAAAAAVla"
            },
        };

    // Good files that exercise the same fields: block header sizes, several blocks, the
    // check types and empty blocks. They must still decode.
    public static TheoryData<string, string, int> GoodFiles =>
        new()
        {
            {
                "good-1-block_header-1.xz",
                "/Td6WFoAAAFpIt42A8ARDSEBCAAAAAAAf9456wEADEhlbGxvCldvcmxkIQoAAAAAQ6OiFQABJQ1xGcS2kEKZDQEAAAAAAVla",
                13
            },
            {
                "good-1-block_header-2.xz",
                "/Td6WFoAAAFpIt42AkARIQEIAAA6TIjhAQAMSGVsbG8KV29ybGQhCgAAAABDo6IVAAEhDXXcqNKQQpkNAQAAAAABWVo=",
                13
            },
            {
                "good-1-block_header-3.xz",
                "/Td6WFoAAAFpIt42AoANIQEIAABREYFZAQAMSGVsbG8KV29ybGQhCgAAAABDo6IVAAEhDXXcqNKQQpkNAQAAAAABWVo=",
                13
            },
            {
                "good-2-lzma2.xz",
                "/Td6WFoAAAFpIt42AgAhAQgAAADYDyMTAQAFSGVsbG8KAAAAFjWWMQIAIQEIAAAA2A8jEwEABldvcmxkIQoAAN3RylMAAhoGGwcAAAbc510+MA2LAgAAAAABWVo=",
                13
            },
            {
                "good-1-check-none.xz",
                "/Td6WFoAAAD/EtlBAgAhAQgAAADYDyMTAQAFSGVsbG8KAgAGV29ybGQhCgAAASANNO2zywZynnoBAAAAAABZWg==",
                13
            },
            {
                "good-1-check-sha256.xz",
                "/Td6WFoAAArh+wyhAgAhAQgAAADYDyMTAQAFSGVsbG8KAgAGV29ybGQhCgCOWTXn4TNozZaI/o9IoJVSk2dqAhViWCx+hI2v4T+wRgABQA2Thk6uGJtLmgEAAAAAClla",
                13
            },
            {
                "good-1-lzma2-5.xz",
                "/Td6WFoAAAFpIt42AgAhARAAAACocI6GAAAAAAAAAAAAAREAO5Zfc5BCmQ0BAAAAAAFZWg==",
                0
            },
            {
                "good-1-empty-bcj-lzma2.xz",
                "/Td6WFoAAAFpIt42AgEFACEBAAB/4PHIAAAAAAAAAAAAAREAO5Zfc5BCmQ0BAAAAAAFZWg==",
                0
            },
        };

    [Theory]
    [MemberData(nameof(BadFiles))]
    public void Bad_File_Throws_InvalidFormatException(string name, string base64)
    {
        using var xz = new XZStream(new MemoryStream(Convert.FromBase64String(base64)));

        var ex = Record.Exception(() => xz.CopyTo(Stream.Null));

        Assert.True(ex is InvalidFormatException, $"{name}: {ex}");
    }

    [Theory]
    [MemberData(nameof(BadFiles))]
    public async ValueTask Bad_File_Throws_InvalidFormatException_Async(string name, string base64)
    {
        using var xz = new XZStream(new MemoryStream(Convert.FromBase64String(base64)));

        var ex = await Record.ExceptionAsync(async () =>
        {
            await xz.CopyToAsync(Stream.Null).ConfigureAwait(false);
        });

        Assert.True(ex is InvalidFormatException, $"{name}: {ex}");
    }

    [Theory]
    [MemberData(nameof(GoodFiles))]
    public void Good_File_Decodes(string name, string base64, int expectedLength)
    {
        using var xz = new XZStream(new MemoryStream(Convert.FromBase64String(base64)));
        using var output = new MemoryStream();

        xz.CopyTo(output);

        Assert.True(output.Length == expectedLength, name);
    }

    [Theory]
    [MemberData(nameof(GoodFiles))]
    public async ValueTask Good_File_Decodes_Async(string name, string base64, int expectedLength)
    {
        using var xz = new XZStream(new MemoryStream(Convert.FromBase64String(base64)));
        using var output = new MemoryStream();

        await xz.CopyToAsync(output).ConfigureAwait(false);

        Assert.True(output.Length == expectedLength, name);
    }

    // The checks run for each of several concatenated streams: a good stream followed by
    // another good one decodes, a good stream followed by a bad one is rejected.
    [Theory]
    [InlineData("good-2-lzma2.xz", 26, false)]
    [InlineData("good-2-lzma2.xz", 26, true)]
    [InlineData("bad-2-index-1.xz", -1, false)]
    [InlineData("bad-2-index-1.xz", -1, true)]
    [InlineData("bad-1-stream_flags-1.xz", -1, false)]
    [InlineData("bad-1-stream_flags-1.xz", -1, true)]
    public async ValueTask Second_Concatenated_Stream_Is_Validated(
        string second,
        int expectedLength,
        bool useAsync
    )
    {
        var first = Convert.FromBase64String(GetBase64(GoodFiles, "good-2-lzma2.xz"));
        var next = Convert.FromBase64String(
            GetBase64(expectedLength < 0 ? BadFiles : GoodFiles, second)
        );
        var data = new byte[first.Length + next.Length];
        first.CopyTo(data, 0);
        next.CopyTo(data, first.Length);
        using var xz = new XZStream(new MemoryStream(data));
        using var output = new MemoryStream();

        var ex = useAsync
            ? await Record.ExceptionAsync(async () =>
            {
                await xz.CopyToAsync(output).ConfigureAwait(false);
            })
            : Record.Exception(() => xz.CopyTo(output));

        if (expectedLength < 0)
        {
            Assert.True(ex is InvalidFormatException, $"{second}: {ex}");
        }
        else
        {
            Assert.Null(ex);
            Assert.Equal(expectedLength, output.Length);
        }
    }

    private static string GetBase64(IEnumerable<ITheoryDataRow> rows, string name)
    {
        foreach (var row in rows)
        {
            var data = row.GetData();
            if ((string?)data[0] == name)
            {
                return (string)data[1]!;
            }
        }
        throw new ArgumentException(name);
    }
}
