using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.IO;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// RAR5 header fields are variable-length integers. A value too large for its field is
/// malformed input and must throw InvalidFormatException, not OverflowException.
/// </summary>
public class RarVIntRangeTests
{
    // 0x1FFFF, three bytes
    private static readonly byte[] _tooLargeForUInt16 = [0xff, 0xff, 0x07];

    // 0x100, two bytes
    private static readonly byte[] _tooLargeForByte = [0x80, 0x02];

    [Fact]
    public void UInt16_Out_Of_Range_Throws_InvalidFormatException()
    {
        using var reader = new MarkingBinaryReader(new MemoryStream(_tooLargeForUInt16));
        Assert.Throws<InvalidFormatException>(() => reader.ReadRarVIntUInt16());
    }

    [Fact]
    public void Byte_Out_Of_Range_Throws_InvalidFormatException()
    {
        using var reader = new MarkingBinaryReader(new MemoryStream(_tooLargeForByte));
        Assert.Throws<InvalidFormatException>(() => reader.ReadRarVIntByte());
    }

    [Fact]
    public async Task UInt16_Out_Of_Range_Throws_InvalidFormatException_Async()
    {
        using var reader = new AsyncMarkingBinaryReader(new MemoryStream(_tooLargeForUInt16));
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await reader.ReadRarVIntUInt16Async()
        );
    }

    [Fact]
    public async Task Byte_Out_Of_Range_Throws_InvalidFormatException_Async()
    {
        using var reader = new AsyncMarkingBinaryReader(new MemoryStream(_tooLargeForByte));
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await reader.ReadRarVIntByteAsync()
        );
    }

    [Fact]
    public void Values_In_Range_Are_Read()
    {
        using var reader = new MarkingBinaryReader(
            new MemoryStream(new byte[] { 0xff, 0xff, 0x03, 0xff, 0x01 })
        );
        Assert.Equal(ushort.MaxValue, reader.ReadRarVIntUInt16());
        Assert.Equal(byte.MaxValue, reader.ReadRarVIntByte());
    }
}
