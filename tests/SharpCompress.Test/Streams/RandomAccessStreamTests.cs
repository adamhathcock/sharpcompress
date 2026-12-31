#if !LEGACY_DOTNET
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.IO;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Streams;

public class RandomAccessStreamTests : TestBase
{
    private readonly byte[] _data = Enumerable.Range(0, 1000).Select(i => (byte)(i * 7)).ToArray();

    private FileStream CreateFile()
    {
        var path = GetScratchPath("data.bin");
        File.WriteAllBytes(path, _data);
        return File.OpenRead(path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Read_AfterSeek_ReturnsTheRequestedRange(bool useAsync)
    {
        using var file = CreateFile();
        using var stream = new RandomAccessStream(file.SafeFileHandle, 100, 800, new byte[64]);

        foreach (var position in new[] { 0, 500, 510, 480, 799, 0 })
        {
            stream.Position = position;
            var expected = _data.Skip(100 + position).Take(Math.Min(200, 800 - position));
            var buffer = new byte[200];
            var read = useAsync
                ? await stream.ReadAsync(buffer, TestContext.Current.CancellationToken)
                : stream.Read(buffer);

            Assert.Equal(expected, buffer.Take(read));
            Assert.Equal(position + read, stream.Position);
        }
        Assert.Equal(-1, SeekAndReadByte(stream, 800));
        Assert.Equal(_data[899], SeekAndReadByte(stream, 799));
        Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
    }

    [Fact]
    public void Read_FromTwoStreams_KeepsSeparatePositions()
    {
        using var file = CreateFile();
        using var first = new RandomAccessStream(file.SafeFileHandle, 0, 1000, new byte[16]);
        using var second = new RandomAccessStream(file.SafeFileHandle, 0, 1000, new byte[16]);
        second.Position = 500;

        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(_data[i], first.ReadByte());
            Assert.Equal(_data[500 + i], second.ReadByte());
        }
    }

    [Fact]
    public void TryGetFile_RejectsStreamsThatAreNotOneFile()
    {
        using var file = CreateFile();
        using var memory = new MemoryStream(_data);
        var options = ReaderOptions.ForExternalStream;
        using var single = new SourceStream(file, _ => null, options);
        using var split = new SourceStream(file, i => i == 1 ? memory : null, options);
        split.LoadAllParts();

        Assert.True(RandomAccessStream.TryGetFile(single, out var found));
        Assert.Same(file, found);
        Assert.False(RandomAccessStream.TryGetFile(split, out _));
        Assert.False(RandomAccessStream.TryGetFile(memory, out _));
    }

    private static int SeekAndReadByte(Stream stream, long position)
    {
        stream.Position = position;
        return stream.ReadByte();
    }
}
#endif
