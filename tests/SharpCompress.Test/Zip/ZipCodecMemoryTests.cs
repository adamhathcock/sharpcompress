#if !LEGACY_DOTNET
using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipCodecMemoryTests : TestBase
{
    [Theory]
    [InlineData("reduce1")]
    [InlineData("reduce2")]
    [InlineData("reduce3")]
    [InlineData("reduce4")]
    [InlineData("implode")]
    [InlineData("ppmd")]
    [InlineData("deflate")]
    public async Task Sliced_Reads_Match_Archive_Across_Entries(string codec)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, $"Zip.{codec}.zip");
        using var archive = ZipArchive.OpenArchive(path);
        using var input = new ForwardOnlyStream(File.OpenRead(path));
        await using var reader = await ReaderFactory.OpenAsyncReader(input);
        var files = archive.Entries.Where(e => !e.IsDirectory).ToDictionary(e => e.Key!);
        while (await reader.MoveToNextEntryAsync())
        {
            if (reader.Entry.IsDirectory)
            {
                continue;
            }
            var entry = files[reader.Entry.Key!];
            files.Remove(reader.Entry.Key!);
            using var expected = new MemoryStream();
            using var source = entry.OpenEntryStream();
            source.CopyTo(expected);
            await using var stream = await reader.OpenEntryStreamAsync();
            await CheckReads(stream, expected.ToArray());
        }
        Assert.Empty(files);
    }

    private static async Task CheckReads(Stream stream, byte[] expected)
    {
        var bytes = new byte[263];
        bytes[0] = bytes[^1] = 255;
        using var memory = new NonArrayMemory(bytes);
        var position = 0;
        var iteration = 0;
        Assert.Equal(0, await stream.ReadAsync(Memory<byte>.Empty));
        while (true)
        {
            var read = (iteration++ % 3) switch
            {
                0 => await stream.ReadAsync(memory.Memory.Slice(1, 261)),
                1 => await stream.ReadAsync(bytes.AsMemory(1, 261)),
                _ => await stream.ReadAsync(bytes, 1, 261, CancellationToken.None),
            };
            if (read == 0)
            {
                break;
            }
            Assert.True(expected.AsSpan(position, read).SequenceEqual(bytes.AsSpan(1, read)));
            position += read;
        }
        Assert.Equal(expected.Length, position);
        Assert.Equal(255, bytes[0]);
        Assert.Equal(255, bytes[^1]);
        Assert.Equal(0, await stream.ReadAsync(memory.Memory));
    }

    private sealed class NonArrayMemory(byte[] bytes) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => bytes;

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin() { }

        protected override void Dispose(bool disposing) { }
    }
}
#endif
