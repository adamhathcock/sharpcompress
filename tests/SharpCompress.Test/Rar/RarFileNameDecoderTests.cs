using SharpCompress.Common.Rar.Headers;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// RAR4 Unicode file names: the ASCII name, a zero byte, then the encoded name.
/// A truncated encoded name must end the name early, like unrar, not index past the array.
/// </summary>
public class RarFileNameDecoderTests
{
    [Fact]
    public void Decodes_Name()
    {
        // high byte 0x04, flags 01 00 00 00: one char with the high byte (U+0431), then 'b'
        byte[] name = [0x61, 0x62, 0x00, 0x04, 0x40, 0x31, 0x62];
        Assert.Equal("\u0431b", FileNameDecoder.Decode(name, 3));
    }

    [Fact]
    public void Truncated_Two_Byte_Char_Ends_Name()
    {
        // flags 10 00: a two-byte char, but only one byte is left; unrar skips it and
        // decodes the next flag (00) as a one-byte char
        byte[] name = [0x61, 0x00, 0x00, 0x80, 0x41];
        Assert.Equal("A", FileNameDecoder.Decode(name, 2));
    }

    [Fact]
    public void Truncated_Run_Ends_Name()
    {
        // flags 11: a run with a correction byte follows, but the correction byte is missing
        byte[] name = [0x61, 0x00, 0x00, 0xc0, 0x85];
        Assert.Equal(string.Empty, FileNameDecoder.Decode(name, 2));
    }

    [Fact]
    public void Missing_High_Byte_Ends_Name()
    {
        byte[] name = [0x61, 0x00];
        Assert.Equal(string.Empty, FileNameDecoder.Decode(name, 2));
    }
}
