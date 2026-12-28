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

public class SevenZipStreamsInfoValidationTests
{
    [Theory]
    // CodersUnpackSize above long.MaxValue (Commons Compress sanityCheckUnpackInfo.bin).
    [InlineData("0104060001090000070B01000101000CFF0000000000000080000000")]
    // A Copy folder without PackInfo.
    [InlineData("0104070B01000101000C00000000")]
    // The same folder in an encoded header.
    [InlineData("17070B01000101000C010000")]
    // UnpackInfo after SubStreamsInfo.
    [InlineData("01040800070B01000101000C00000000")]
    public void Malformed_Streams_Info_Throws_InvalidFormatException(string header)
    {
        using var stream = CreateArchive(header);

        Assert.Throws<InvalidFormatException>(() =>
        {
            using var archive = ArchiveFactory.OpenArchive(stream);
            _ = archive.Entries.ToList();
        });
    }

    [Theory]
    [InlineData("0104060001090000070B01000101000CFF0000000000000080000000")]
    [InlineData("0104070B01000101000C00000000")]
    [InlineData("17070B01000101000C010000")]
    [InlineData("01040800070B01000101000C00000000")]
    public async Task Malformed_Streams_Info_Throws_InvalidFormatException_Async(string header)
    {
        using var stream = CreateArchive(header);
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
    // SubStreamsInfo without UnpackInfo (Commons Compress COMPRESS-492.7z).
    [InlineData("010408000000")]
    // An encoded header whose streams info is empty (OSS-Fuzz CompressSevenZFuzzer).
    [InlineData("1700")]
    public void Streams_Info_Without_Folders_Is_Empty(string header)
    {
        using var stream = CreateArchive(header);
        using var archive = ArchiveFactory.OpenArchive(stream);

        Assert.Empty(archive.Entries);
    }

    [Theory]
    [InlineData("010408000000")]
    [InlineData("1700")]
    public async Task Streams_Info_Without_Folders_Is_Empty_Async(string header)
    {
        using var stream = CreateArchive(header);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            cancellationToken: CancellationToken.None
        );

        var count = 0;
        await foreach (var entry in archive.EntriesAsync.WithCancellation(CancellationToken.None))
        {
            count++;
        }

        Assert.Equal(0, count);
    }

    private static MemoryStream CreateArchive(string hexHeader)
    {
        var header = new byte[hexHeader.Length / 2];
        for (var i = 0; i < header.Length; i++)
        {
            header[i] = Convert.ToByte(hexHeader.Substring(2 * i, 2), 16);
        }
        var crc = Crc32Stream.Compute(
            Crc32Stream.DEFAULT_POLYNOMIAL,
            Crc32Stream.DEFAULT_SEED,
            header
        );
        var stream = new MemoryStream();
        SevenZipSignatureHeaderWriter.WriteFinal(stream, 0, (ulong)header.Length, crc);
        stream.Write(header, 0, header.Length);
        stream.Position = 0;
        return stream;
    }
}
