/*
 * BCJTests.cs -- XZ converter test class
 * <Contribution by Louis-Michel Bergeron, on behalf of aDolus Technolog Inc., 2022>
 */

using System.IO;
using System.Linq;
using SharpCompress.Common;
using SharpCompress.Compressors.Xz.Filters;
using Xunit;

namespace SharpCompress.Test.Xz.Filters;

public class BcjTests : XzTestsBase
{
    private readonly ArmFilter _armFilter;
    private readonly ArmThumbFilter _armtFilter;
    private readonly Arm64Filter _arm64Filter;
    private readonly DeltaFilter _deltaFilter;
    private readonly IA64Filter _ia64Filter;
    private readonly PowerPCFilter _ppcFilter;
    private readonly RiscVFilter _riscvFilter;
    private readonly SparcFilter _sparcFilter;
    private readonly X86Filter _x86Filter;

    public BcjTests()
    {
        _armFilter = new ArmFilter();
        _armtFilter = new ArmThumbFilter();
        _arm64Filter = new Arm64Filter();
        _deltaFilter = new DeltaFilter();
        _ia64Filter = new IA64Filter();
        _ppcFilter = new PowerPCFilter();
        _riscvFilter = new RiscVFilter();
        _sparcFilter = new SparcFilter();
        _x86Filter = new X86Filter();
    }

    [Fact]
    public void IsOnlyAllowedLast()
    {
        Assert.False(_armFilter.AllowAsLast);
        Assert.True(_armFilter.AllowAsNonLast);

        Assert.False(_armtFilter.AllowAsLast);
        Assert.True(_armtFilter.AllowAsNonLast);

        Assert.False(_ia64Filter.AllowAsLast);
        Assert.True(_ia64Filter.AllowAsNonLast);

        Assert.False(_ppcFilter.AllowAsLast);
        Assert.True(_ppcFilter.AllowAsNonLast);

        Assert.False(_sparcFilter.AllowAsLast);
        Assert.True(_sparcFilter.AllowAsNonLast);

        Assert.False(_x86Filter.AllowAsLast);
        Assert.True(_x86Filter.AllowAsNonLast);

        Assert.False(_arm64Filter.AllowAsLast);
        Assert.True(_arm64Filter.AllowAsNonLast);

        Assert.False(_riscvFilter.AllowAsLast);
        Assert.True(_riscvFilter.AllowAsNonLast);

        Assert.False(_deltaFilter.AllowAsLast);
        Assert.True(_deltaFilter.AllowAsNonLast);
    }

    [Fact]
    public void ChangesStreamSize()
    {
        Assert.False(_armFilter.ChangesDataSize);
        Assert.False(_armtFilter.ChangesDataSize);
        Assert.False(_ia64Filter.ChangesDataSize);
        Assert.False(_ppcFilter.ChangesDataSize);
        Assert.False(_sparcFilter.ChangesDataSize);
        Assert.False(_x86Filter.ChangesDataSize);
        Assert.False(_arm64Filter.ChangesDataSize);
        Assert.False(_riscvFilter.ChangesDataSize);
        Assert.False(_deltaFilter.ChangesDataSize);
    }

    [Theory]
    [InlineData(new byte[] { 0 })]
    [InlineData(new byte[] { 0, 0, 0, 0, 0 })]
    public void OnlyAcceptsOneByte(byte[] bytes)
    {
        InvalidFormatException ex;
        ex = Assert.Throws<InvalidFormatException>(() => _armFilter.Init(bytes));
        Assert.Equal("ARM properties unexpected length", ex.Message);

        ex = Assert.Throws<InvalidFormatException>(() => _armtFilter.Init(bytes));
        Assert.Equal("ARM Thumb properties unexpected length", ex.Message);

        ex = Assert.Throws<InvalidFormatException>(() => _ia64Filter.Init(bytes));
        Assert.Equal("IA64 properties unexpected length", ex.Message);

        ex = Assert.Throws<InvalidFormatException>(() => _ppcFilter.Init(bytes));
        Assert.Equal("PPC properties unexpected length", ex.Message);

        ex = Assert.Throws<InvalidFormatException>(() => _sparcFilter.Init(bytes));
        Assert.Equal("SPARC properties unexpected length", ex.Message);

        ex = Assert.Throws<InvalidFormatException>(() => _x86Filter.Init(bytes));
        Assert.Equal("X86 properties unexpected length", ex.Message);

        ex = Assert.Throws<InvalidFormatException>(() => _arm64Filter.Init(bytes));
        Assert.Equal("ARM64 properties unexpected length", ex.Message);

        ex = Assert.Throws<InvalidFormatException>(() => _riscvFilter.Init(bytes));
        Assert.Equal("RISC-V properties unexpected length", ex.Message);
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0, 0 })]
    public void DeltaNeedsOneByte(byte[] bytes)
    {
        var ex = Assert.Throws<InvalidFormatException>(() => _deltaFilter.Init(bytes));
        Assert.Equal("Delta properties unexpected length", ex.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    [InlineData(256)]
    public void DeltaAddsTheByteAtTheDistance(int distance)
    {
        var expected = Enumerable.Range(0, 20000).Select(i => (byte)(i * i / 7)).ToArray();
        var encoded = expected
            .Select((value, i) => i < distance ? value : (byte)(value - expected[i - distance]))
            .ToArray();

        _deltaFilter.Init(new[] { (byte)(distance - 1) });
        _deltaFilter.SetBaseStream(new MemoryStream(encoded));
        var decoded = new MemoryStream();
        _deltaFilter.CopyTo(decoded);

        Assert.Equal(expected, decoded.ToArray());
    }
}
