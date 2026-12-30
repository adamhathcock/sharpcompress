using System;
using System.IO;
using System.Linq;
using SharpCompress.Archives;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Streams;

public class SingleByteReadTests : TestBase
{
    [Theory]
    [InlineData("Rar.rar", true)]
    [InlineData("Rar.rar", false)]
    [InlineData("Rar.solid.rar", true)]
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
