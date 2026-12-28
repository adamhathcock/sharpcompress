using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

// When the end record declares entries but its directory offset leads to something else, the
// Archive API used to report an empty archive while the Reader API still found the entries.
public class ZipMissingCentralDirectoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Corrupted_Central_Directory_Signature_Throws_ArchiveException(bool async)
    {
        var zip = CreateZip();
        var directory = IndexOf(zip, 0x02014b50);
        zip[directory] = (byte)'X';

        await Assert.ThrowsAsync<ArchiveException>(() => CountEntries(zip, async));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wrong_Central_Directory_Offset_Throws_ArchiveException(bool async)
    {
        var zip = CreateZip();
        // Point the end record one byte past the start of the directory. An offset before it
        // would be taken for data in front of the archive.
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(zip.Length - 6));
        BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(zip.Length - 6), offset + 1);

        await Assert.ThrowsAsync<ArchiveException>(() => CountEntries(zip, async));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Valid_Archive_Still_Lists_Entries(bool async) =>
        Assert.Equal(2, await CountEntries(CreateZip(), async));

    private static byte[] CreateZip()
    {
        using var output = new MemoryStream();
        using (var writer = new ZipWriter(output, new ZipWriterOptions(CompressionType.Deflate)))
        {
            foreach (var name in new[] { "a.txt", "b.txt" })
            {
                writer.Write(
                    name,
                    new MemoryStream(Encoding.ASCII.GetBytes(name)),
                    new DateTime(2020, 1, 2, 3, 4, 6)
                );
            }
        }
        return output.ToArray();
    }

    private static int IndexOf(byte[] bytes, uint signature)
    {
        for (var i = 0; i + 4 <= bytes.Length; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) == signature)
            {
                return i;
            }
        }
        throw new InvalidOperationException("Signature not found.");
    }

    private static async Task<int> CountEntries(byte[] bytes, bool async)
    {
        if (async)
        {
            await using var archive = await ZipArchive.OpenAsyncArchive(
                new MemoryStream(bytes),
                ReaderOptions.ForExternalStream
            );
            return (await archive.EntriesAsync.ToListAsync()).Count;
        }

        using var syncArchive = ZipArchive.OpenArchive(
            new MemoryStream(bytes),
            ReaderOptions.ForExternalStream
        );
        return syncArchive.Entries.Count();
    }
}
