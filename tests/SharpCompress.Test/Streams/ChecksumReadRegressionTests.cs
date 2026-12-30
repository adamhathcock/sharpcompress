using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.GZip;
using SharpCompress.Common.SevenZip;
using SharpCompress.Crypto;
using Xunit;

namespace SharpCompress.Test.Streams;

public class ChecksumReadRegressionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadByte_Uses_Array_Read_And_Preserves_Crc_Validation_Point(bool gzip)
    {
        byte[] payload = [0, 255];
        var badCrc = Crc32Stream.Compute(payload) ^ 1u;
        using var input = new ArrayReadStream(payload);
        using Stream stream = gzip
            ? new GZipChecksumValidationStream(input, Stream.Null, "test", badCrc, 2)
            : new SevenZipCrcStream(input, badCrc, 2, "test", false);
        Assert.Equal(0, stream.ReadByte());
        // GZip checks at EOF; 7z checks as soon as the declared size is reached.
        if (gzip)
        {
            Assert.Equal(255, stream.ReadByte());
        }
        Assert.Throws<InvalidFormatException>(() => stream.ReadByte());
    }

    private sealed class ArrayReadStream(byte[] data) : MemoryStream(data)
    {
        public override int ReadByte() => throw new NotSupportedException();
    }

#if NET8_0_OR_GREATER
    [Fact]
    public void ReadByte_Reuses_Buffer_And_Checks_Last_Byte()
    {
        var payload = new byte[4096];
        using var stream = new ChecksumValidationStream(
            new MemoryStream(payload),
            new ChecksumDescriptor(ChecksumKind.Crc32, Crc32Stream.Compute(payload) ^ 1u, true),
            "test",
            payload.Length
        );
        Assert.Equal(0, stream.ReadByte());
        var before = GC.GetAllocatedBytesForCurrentThread();
        var sum = 0;
        for (var i = 1; i < payload.Length - 1; i++)
        {
            sum += stream.ReadByte();
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, sum);
        Assert.True(allocated < 1024, $"ReadByte allocated {allocated} bytes.");
        Assert.Throws<InvalidFormatException>(() => stream.ReadByte());
    }
#endif

    [Fact]
    public void Crc_Includes_Data_Beyond_The_Declared_Size()
    {
        byte[] payload = [1, 2, 3];
        var crc = Crc32Stream.Compute(payload);
        using var stream = new ChecksumValidationStream(
            new MemoryStream([1, 2, 3, 4]),
            new ChecksumDescriptor(ChecksumKind.Crc32, crc, true),
            "test",
            payload.Length
        );
        Assert.Equal(payload.Length, stream.Read(new byte[3], 0, 3));
        Assert.Equal(4, stream.ReadByte());
        Assert.Throws<InvalidFormatException>(() => stream.ReadByte());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zero_Length_Read_Does_Not_Validate(bool gzip)
    {
        byte[] payload = [1, 2, 3];
        var crc = Crc32Stream.Compute(payload);
        using var input = new MemoryStream(payload);
        using var raw = new MemoryStream();
        using Stream stream = gzip
            ? new GZipChecksumValidationStream(input, raw, "test", crc, 3)
            : new ChecksumValidationStream(
                input,
                new ChecksumDescriptor(ChecksumKind.Crc32, crc, true),
                "test"
            );
        Assert.Equal(0, stream.Read(Array.Empty<byte>(), 0, 0));
        Assert.Equal(0, await stream.ReadAsync(Array.Empty<byte>(), 0, 0, CancellationToken.None));
#if !LEGACY_DOTNET
        Assert.Equal(0, stream.Read(Span<byte>.Empty));
        Assert.Equal(0, await stream.ReadAsync(Memory<byte>.Empty, CancellationToken.None));
#endif
        using var output = new MemoryStream();
        await stream.CopyToAsync(output, 81920, CancellationToken.None);
        Assert.Equal(payload, output.ToArray());
    }
}
