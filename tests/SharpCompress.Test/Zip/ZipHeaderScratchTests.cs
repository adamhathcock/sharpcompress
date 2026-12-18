using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipHeaderScratchTests
{
    [Theory]
    [InlineData(32, false)]
    [InlineData(32, true)]
    [InlineData(1024, false)]
    [InlineData(1024, true)]
    public async Task Decoder_Owns_Exact_Name_And_Comment_Arrays(int length, bool useAsync)
    {
        var captured = new List<byte[]>();
        var encoding = new ArchiveEncoding
        {
            CustomDecoder = (bytes, offset, count, type) =>
            {
                Assert.Equal(EncodingType.UTF8, type);
                Assert.Equal(0, offset);
                Assert.Equal(bytes.Length, count);
                captured.Add(bytes);
                return Encoding.UTF8.GetString(bytes);
            },
        };
        foreach (var letter in "abc")
        {
            var name = new string(letter, length);
            var comment = $"comment {letter}";
            using var input = new MemoryStream(Header(name, comment));
            var entry = new DirectoryEntryHeader(encoding);
            if (useAsync)
            {
                using var reader = new AsyncBinaryReader(input);
                await entry.Read(reader);
            }
            else
            {
                using var reader = new BinaryReader(input);
                entry.Read(reader);
            }
            Assert.Equal(name, entry.Name);
            Assert.Equal(comment, entry.Comment);
        }
        Assert.Equal(6, captured.Count);
        Assert.Equal(new string('a', length), Encoding.UTF8.GetString(captured[0]));
        Assert.Equal("comment a", Encoding.UTF8.GetString(captured[1]));
    }

    [Fact]
    public async Task Truncated_Comment_Uses_Only_Valid_Bytes_Or_Throws_On_Exact_Read()
    {
        var bytes = Header("file", "comment");
        using var input = new MemoryStream(bytes, 0, bytes.Length - 3);
        var entry = new DirectoryEntryHeader(new ArchiveEncoding());
        using var reader = new BinaryReader(input);
        entry.Read(reader);
        Assert.Equal("comm", entry.Comment);
        input.Position = 0;
        using var asyncReader = new AsyncBinaryReader(input);
        await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
            await entry.Read(asyncReader)
        );
    }

    private static byte[] Header(string name, string comment)
    {
        var header = new byte[42];
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)HeaderFlags.Efs);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), (ushort)name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), (ushort)comment.Length);
        return header.Concat(Encoding.ASCII.GetBytes(name + comment)).ToArray();
    }
}
