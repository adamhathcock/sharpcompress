using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;
using AwesomeAssertions;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class Zip64LocalHeaderTests
{
    private static readonly DateTime Modified = new(2024, 1, 1);

    // APPNOTE 4.5.3: a size may only be in the ZIP64 extra field when the
    // matching header field is 0xFFFFFFFF.
    [Theory]
    [InlineData(CompressionType.None, false, false)]
    [InlineData(CompressionType.None, false, true)]
    [InlineData(CompressionType.None, true, false)]
    [InlineData(CompressionType.None, true, true)]
    [InlineData(CompressionType.Deflate, false, false)]
    [InlineData(CompressionType.Deflate, false, true)]
    [InlineData(CompressionType.Deflate, true, false)]
    [InlineData(CompressionType.Deflate, true, true)]
    public async Task Zip64_Local_Headers_Mark_Sizes_Held_In_The_Extra_Field(
        CompressionType compressionType,
        bool forwardOnly,
        bool useAsync
    )
    {
        var zip = await WriteAsync(compressionType, forwardOnly, useAsync, useZip64: true);

        foreach (var name in new[] { "dir/", "file.txt", "empty" })
        {
            var header = FindLocalHeader(zip, name);
            BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(18)).Should().Be(uint.MaxValue);
            BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(22)).Should().Be(uint.MaxValue);
            BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(28)).Should().Be(20);
        }

        using var reader = ReaderFactory.OpenReader(new MemoryStream(zip));
        reader.MoveToNextEntry().Should().BeTrue();
        reader.Entry.IsDirectory.Should().BeTrue();
        ReadNext(reader).Should().Equal(1, 2, 3);
        ReadNext(reader).Should().BeEmpty();
        reader.MoveToNextEntry().Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Local_Headers_Without_Zip64_Hold_The_Sizes(bool useAsync)
    {
        var zip = await WriteAsync(CompressionType.None, false, useAsync, useZip64: false);

        var header = FindLocalHeader(zip, "file.txt");
        BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(18)).Should().Be(3);
        BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(22)).Should().Be(3);
        BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(28)).Should().Be(0);
    }

    private static async Task<byte[]> WriteAsync(
        CompressionType compressionType,
        bool forwardOnly,
        bool useAsync,
        bool useZip64
    )
    {
        using var output = new MemoryStream();
        var target = forwardOnly ? new ForwardOnlyStream(output) : (Stream)output;
        var options = new ZipWriterOptions(compressionType)
        {
            UseZip64 = useZip64,
            LeaveStreamOpen = true,
        };
        using var file = new MemoryStream(new byte[] { 1, 2, 3 });
        using var empty = new MemoryStream();
        if (useAsync)
        {
            await using var writer = new ZipWriter(target, options);
            await writer.WriteDirectoryAsync("dir", Modified);
            await writer.WriteAsync("file.txt", file, Modified);
            await writer.WriteAsync("empty", empty, Modified);
        }
        else
        {
            using var writer = new ZipWriter(target, options);
            writer.WriteDirectory("dir", Modified);
            writer.Write("file.txt", file, Modified);
            writer.Write("empty", empty, Modified);
        }

        return output.ToArray();
    }

    private static ReadOnlySpan<byte> FindLocalHeader(byte[] zip, string name)
    {
        var index = zip.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(name));
        var header = zip.AsSpan(index - 30);
        BinaryPrimitives.ReadUInt32LittleEndian(header).Should().Be(0x04034b50);
        return header;
    }

    private static byte[] ReadNext(IReader reader)
    {
        reader.MoveToNextEntry().Should().BeTrue();
        using var content = new MemoryStream();
        reader.WriteEntryTo(content);
        return content.ToArray();
    }
}
