#if !LEGACY_DOTNET
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Streams;

[Collection(SharedArrayPoolCollection.Name)]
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
        using var stream = new RandomAccessStream(file.SafeFileHandle, 100, 800, 64);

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
        using var first = new RandomAccessStream(file.SafeFileHandle, 0, 1000, 16);
        using var second = new RandomAccessStream(file.SafeFileHandle, 0, 1000, 16);
        second.Position = 500;

        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(_data[i], first.ReadByte());
            Assert.Equal(_data[500 + i], second.ReadByte());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dispose_ReturnsTheBufferOnce(bool useAsync)
    {
        using var file = CreateFile();
        using var recorder = new SharedArrayPoolRecorder();
        var stream = new RandomAccessStream(file.SafeFileHandle, 0, 1000, 64);
        Assert.Equal(_data[0], stream.ReadByte());

        for (var i = 0; i < 2; i++)
        {
            if (useAsync)
            {
                await stream.DisposeAsync();
            }
            else
            {
                stream.Dispose();
            }
        }

        Assert.Equal(1, recorder.RentCount);
        recorder.AssertAllReturned();
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
        Assert.Throws<ObjectDisposedException>(() => stream.Read(new byte[10]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Read_LargeRequest_DoesNotUseABuffer(bool useAsync)
    {
        using var file = CreateFile();
        using var recorder = new SharedArrayPoolRecorder();
        using var stream = new RandomAccessStream(file.SafeFileHandle, 100, 800, 64);
        var buffer = new byte[5000];

        var read = useAsync
            ? await stream.ReadAsync(buffer, TestContext.Current.CancellationToken)
            : stream.Read(buffer);

        Assert.Equal(_data[100..900], buffer[..read]);
        Assert.Equal(800, stream.Position);
        Assert.Equal(0, recorder.RentCountOf<byte>());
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
