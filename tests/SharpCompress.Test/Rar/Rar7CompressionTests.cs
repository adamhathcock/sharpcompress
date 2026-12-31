using System;
using System.IO;
using Xunit;

namespace SharpCompress.Test.Rar;

public class Rar7CompressionTests : TestBase
{
    private string Fixture(string name) => Path.Combine(TEST_ARCHIVES_PATH, $"Rar7.{name}.rar");

    // Fixed compression vint offsets in the constructed archives. Check each part
    // independently of the library parser, including the solid predecessor.
    [Theory]
    [InlineData("compat", 31, 0x100d81)]
    [InlineData("native", 32, 0x0d81)]
    [InlineData("mixed", 31, 0x100d81)]
    [InlineData("mixed", 183, 0x0dc1)]
    [InlineData("split.part1", 31, 0x0d81)]
    [InlineData("split.part2", 32, 0x0d81)]
    public void Compression_Info(string name, int offset, int expected)
    {
        var bytes = File.ReadAllBytes(Fixture(name));
        var actual = 0;
        for (var shift = 0; shift <= 21; shift += 7)
        {
            var value = bytes[offset++];
            actual |= (value & 127) << shift;
            if (value < 128)
            {
                Assert.Equal(expected, actual);
                return;
            }
        }
        Assert.Fail("Unterminated compression information");
    }
}
