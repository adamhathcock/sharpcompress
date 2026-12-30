using System;
using System.IO;
using System.Linq;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Streams;

public class SingleByteReadTests : TestBase
{
    [Fact]
    public void Rar_ReadByte_Checks_Crc_At_Eof()
    {
        using var archive = ArchiveFactory.OpenArchive(Path.Combine(TEST_ARCHIVES_PATH, "Rar.rar"));
        var entry = (RarArchiveEntry)archive.Entries.First(e => !e.IsDirectory && e.Size > 0);
        entry.FileHeader.FileCrc.NotNull()[0] ^= 0xFF;
        using var stream = entry.OpenEntryStream();
        for (long i = 0; i < entry.Size; i++)
        {
            Assert.NotEqual(-1, stream.ReadByte());
        }
        Assert.Throws<InvalidFormatException>(() => stream.ReadByte());
    }

    [Fact]
    public void Shrink_ReadByte_Rejects_Disposed_Output()
    {
        using var archive = ArchiveFactory.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "Zip.shrink.zip"),
            new ReaderOptions { CheckCrc = false }
        );
        using var stream = archive
            .Entries.First(e => !e.IsDirectory && e.Size > 0)
            .OpenEntryStream();
        Assert.NotEqual(-1, stream.ReadByte());
        stream.Dispose();
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
    }

    [Theory]
    [InlineData("Rar.rar", true)]
    [InlineData("Rar.rar", false)]
    [InlineData("Rar.solid.rar", true)]
    [InlineData("Zip.deflate.zip", false)]
    [InlineData("Zip.deflate.zip", true)]
    [InlineData("7Zip.BCJ.7z", true)]
    [InlineData("7Zip.delta.7z", false)]
    [InlineData("7Zip.PPMd.7z", true)]
    [InlineData("7Zip.ZSTD.7z", true)]
    [InlineData("Zip.ppmd.zip", false)]
    [InlineData("Zip.implode.zip", false)]
    [InlineData("Zip.shrink.zip", false)]
    // The first entry in the Reduce fixture uses Shrink.
    [InlineData("Zip.reduce1.zip", false, 1)]
    public void Entry_ReadByte_Matches_Buffered_Reads(string name, bool checkCrc, int index = 0)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, name);
        CheckReads(read =>
        {
            using var archive = ArchiveFactory.OpenArchive(
                path,
                new ReaderOptions { CheckCrc = checkCrc }
            );
            using var stream = archive
                .Entries.Where(e => !e.IsDirectory && e.Size > 8192)
                .ElementAt(index)
                .OpenEntryStream();
            read(stream);
        });
    }

    [Fact]
    public void XZ_ReadByte_Matches_Buffered_Reads() =>
        CheckReads(read =>
        {
            using var file = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.xz"));
            using var stream = new XZStream(file);
            read(stream);
        });

    [Fact]
    public void GZip_ReadByte_Matches_Buffered_Reads() =>
        CheckReads(read =>
        {
            using var file = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
            using var stream = new GZipStream(file, CompressionMode.Decompress);
            read(stream);
        });

    [Fact]
    public void Zlib_ReadByte_Matches_Buffered_Reads()
    {
        using var output = new MemoryStream();
        using (var writer = new ZlibStream(output, CompressionMode.Compress))
        {
            var data = new byte[8192];
            new Random(42).NextBytes(data);
            writer.Write(data, 0, data.Length);
        }
        var compressed = output.ToArray();
        CheckReads(read =>
        {
            using var input = new MemoryStream(compressed);
            using var stream = new ZlibStream(input, CompressionMode.Decompress);
            read(stream);
        });
    }

    private static void CheckReads(Action<Action<Stream>> withStream)
    {
        using var expected = new MemoryStream();
        withStream(stream => stream.CopyTo(expected));
        withStream(stream =>
        {
            using var actual = new MemoryStream();
            actual.WriteByte(checked((byte)stream.ReadByte()));
            var bytes = new byte[4096];
            var count = stream.Read(bytes, 1, 63);
            actual.Write(bytes, 1, count);
#if NET8_0_OR_GREATER
            var before = GC.GetAllocatedBytesForCurrentThread();
#endif
            for (var i = 0; i < bytes.Length; i++)
            {
                bytes[i] = checked((byte)stream.ReadByte());
            }
#if NET8_0_OR_GREATER
            // Allow decoder refills but catch Stream.ReadByte's 32-byte allocation per call.
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated < 64 * 1024, $"4096 byte reads allocated {allocated} bytes.");
#endif
            actual.Write(bytes, 0, bytes.Length);
            stream.CopyTo(actual);
            Assert.Equal(-1, stream.ReadByte());
            Assert.Equal(expected.ToArray(), actual.ToArray());
        });
    }
}
