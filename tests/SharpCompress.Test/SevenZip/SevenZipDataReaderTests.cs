using System;
using System.IO;
using System.Text;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Crypto;
using SharpCompress.IO;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipDataReaderTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(7)]
    public void ReadString_Uses_Utf16_Alignment_From_Odd_Start(int blockSize)
    {
        // A and Ā have adjacent zero bytes. The first terminator starts at
        // byte five and crosses a six-byte block boundary.
        byte[] bytes = [42, 65, 0, 0, 1, 0, 0, 0, 0, 37];
        using var storage = new PooledMemoryStream(0, Math.Max(1, blockSize));
        storage.Write(bytes, 0, bytes.Length);
        var reader =
            blockSize == 0 ? new DataReader(bytes, 0, bytes.Length) : new DataReader(storage);
        reader.SkipData(1);
        Assert.Equal("AĀ", reader.ReadString());
        Assert.Equal(7, reader.Offset);
        Assert.Empty(reader.ReadString());
        Assert.Equal(37, reader.ReadByte());
        Assert.Equal(bytes.Length, storage.Position);
    }

    [Fact]
    public void ReadString_Ignores_Zero_Bytes_Beyond_Reader_Bounds()
    {
        byte[] bytes = [65, 0, 0, 0];
        using var storage = new PooledMemoryStream(0, 8);
        storage.Write(bytes, 0, 3);
        var reader = new DataReader(storage);
        storage.WriteByte(0);
        foreach (var bounded in new[] { reader, new DataReader(bytes, 0, 3) })
        {
            Assert.Throws<IncompleteArchiveException>(() => bounded.ReadString());
            Assert.Equal(0, bounded.Offset);
        }
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 7)]
    [InlineData(true, 1024)]
    public void DataReader_Reads_And_Clones_Across_Storage_Boundaries(bool pooled, int blockSize)
    {
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
        {
            writer.Write(0x12345678u);
            writer.Write(0x123456789abcdef0ul);
        }
        data.WriteEncodedUInt64(ulong.MaxValue);
        // The surrogate pair crosses a UTF-16 decoding chunk as well as pooled blocks.
        var name = new string('x', 127) + "\U0001f600" + new string('y', 130);
        const string nextName = "é\U0001f600";
        var nameBytes = Encoding.Unicode.GetBytes(name + "\0" + nextName + "\0");
        data.Write(nameBytes, 0, nameBytes.Length);
        using var storage = new PooledMemoryStream(0, blockSize);
        var bytes = data.ToArray();
        storage.Write(bytes, 0, bytes.Length);
        var reader = pooled ? new DataReader(storage) : new DataReader(bytes, 0, bytes.Length);
        Assert.Equal(0x12345678u, reader.ReadUInt32());
        var clone = reader.Clone();
        Assert.Equal(0x123456789abcdef0ul, clone.ReadUInt64());
        Assert.Equal(4, reader.Offset);
        Assert.Equal(0x123456789abcdef0ul, reader.ReadUInt64());
        Assert.Equal(ulong.MaxValue, reader.ReadNumber());
        Assert.Equal(ulong.MaxValue, clone.ReadNumber());
        Assert.Equal(name, reader.ReadString());
        Assert.Equal(name, clone.ReadString());
        Assert.Equal(nextName, reader.ReadString());
        Assert.Equal(nextName, clone.ReadString());
        Assert.Equal(0, reader.Remaining);
        Assert.Throws<IncompleteArchiveException>(() => reader.ReadByte());
        Assert.Throws<IncompleteArchiveException>(() => reader.SkipData(1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DataReader_Bounds_Bulk_Reads_And_Unterminated_Strings(bool pooled)
    {
        byte[] bytes = [1, 2, 3, 4, 5];
        using var storage = new PooledMemoryStream(0, 3);
        storage.Write(bytes, 0, bytes.Length);
        var reader = pooled ? new DataReader(storage) : new DataReader(bytes, 0, bytes.Length);
        var output = new byte[4];
        reader.SkipData(1);
        reader.ReadBytes(output, 0, output.Length);
        Assert.Equal(new byte[] { 2, 3, 4, 5 }, output);
        Assert.Throws<IncompleteArchiveException>(() => reader.ReadBytes(output, 0, 1));
        var stringReader = pooled
            ? new DataReader(storage)
            : new DataReader(bytes, 0, bytes.Length);
        Assert.Throws<IncompleteArchiveException>(() => stringReader.ReadString());
    }
}
