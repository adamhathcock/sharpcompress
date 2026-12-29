using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Crypto;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.SevenZip;

// Archives before version 0.3 skip the file count preflight because their property sizes
// may be wrong. The counts must still agree after the header is parsed.
public class SevenZipLegacyFileCountTests
{
    // Header with one Copy folder holding one 4 byte stream, followed by FilesInfo.
    private const string Streams = "0104060001090400070B01000101000C040000";

    // Two files with streams, one stream.
    private const string TwoFiles = "0502110900610000006200000000";

    // The name property declares one byte but the parser reads the names across the
    // following EmptyStream property, so it sees two files with streams.
    private const string HiddenEmptyStream = "05021101000E01400000004100000000";

    // One file marked as an empty stream: no file has a stream, but the archive has one.
    private const string OnlyEmptyStream = "05010E01801105006100000000";

    // File "b" is marked as an empty stream, so the counts agree.
    private const string OneEmptyStream = "05020E0140110900610000006200000000";

    [Theory]
    [InlineData(TwoFiles, 2)]
    [InlineData(OnlyEmptyStream, 2)]
    [InlineData(HiddenEmptyStream, 2)]
    [InlineData(TwoFiles, 4)]
    public void File_Count_Mismatch_Throws_InvalidFormatException(string files, byte minor)
    {
        using var stream = CreateArchive(Streams + files + "00", minor);

        Assert.Throws<InvalidFormatException>(() =>
        {
            using var archive = ArchiveFactory.OpenArchive(stream);
            _ = archive.Entries.ToList();
        });
    }

    [Theory]
    [InlineData(TwoFiles, 2)]
    [InlineData(OnlyEmptyStream, 2)]
    [InlineData(HiddenEmptyStream, 2)]
    [InlineData(TwoFiles, 4)]
    public async Task File_Count_Mismatch_Throws_InvalidFormatException_Async(
        string files,
        byte minor
    )
    {
        using var stream = CreateArchive(Streams + files + "00", minor);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);

        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await using var archive = await ArchiveFactory.OpenAsyncArchive(
                asyncStream,
                cancellationToken: CancellationToken.None
            );
            await foreach (
                var entry in archive.EntriesAsync.WithCancellation(CancellationToken.None)
            ) { }
        });
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Matching_File_Count_Opens(byte minor)
    {
        using (var stream = CreateArchive(Streams + OneEmptyStream + "00", minor))
        using (var archive = ArchiveFactory.OpenArchive(stream))
        {
            Check(archive.Entries.ToList());
        }

        using var source = CreateArchive(Streams + OneEmptyStream + "00", minor);
        using var asyncStream = new AsyncOnlyStream(source, disposeStream: false);
        await using var asyncArchive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            cancellationToken: CancellationToken.None
        );
        Check(await asyncArchive.EntriesAsync.ToListAsync());

        static void Check(System.Collections.Generic.List<IArchiveEntry> entries)
        {
            Assert.Equal(2, entries.Count);
            Assert.Equal("a", entries[0].Key);
            Assert.Equal(4, entries[0].Size);
            Assert.Equal("b", entries[1].Key);
            Assert.True(entries[1].IsDirectory);
        }
    }

    private static MemoryStream CreateArchive(string hexHeader, byte minor)
    {
        var header = new byte[hexHeader.Length / 2];
        for (var i = 0; i < header.Length; i++)
        {
            header[i] = Convert.ToByte(hexHeader.Substring(2 * i, 2), 16);
        }
        byte[] packedData = [(byte)'A', (byte)'B', (byte)'C', (byte)'D'];
        var crc = Crc32Stream.Compute(
            Crc32Stream.DEFAULT_POLYNOMIAL,
            Crc32Stream.DEFAULT_SEED,
            header
        );
        var stream = new MemoryStream();
        SevenZipSignatureHeaderWriter.WriteFinal(
            stream,
            (ulong)packedData.Length,
            (ulong)header.Length,
            crc
        );
        stream.Write(packedData, 0, packedData.Length);
        stream.Write(header, 0, header.Length);
        // The start header CRC covers only the next header fields, not the version.
        stream.GetBuffer()[7] = minor;
        stream.Position = 0;
        return stream;
    }
}
