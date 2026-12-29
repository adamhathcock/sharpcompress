using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Crypto;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.SevenZip;

// Pack positions are 32 + the header's pack position + the preceding pack sizes. Values near
// long.MaxValue must not wrap to a negative stream position.
public class SevenZipPackPositionTests
{
    // 0x7FFFFFFFFFFFFFF0 and long.MaxValue as 7z numbers.
    private const string Big = "FFF0FFFFFFFFFFFF7F";
    private const string Max = "FFFFFFFFFFFFFFFF7F";

    // One Copy folder with a 4 byte stream.
    private const string CopyFolder = "070B01000101000C0400";

    // FilesInfo with one file "a", or two files "a" and "b".
    private const string OneFile = "0501110500610000000000";
    private const string TwoFiles = "050211090061000000620000000000";

    public static TheoryData<string> Headers =>
        new()
        {
            // Main streams pack position + 32 wraps.
            "0104" + "06" + Big + "01090400" + CopyFolder + "00" + OneFile,
            // The first of two pack streams is long.MaxValue bytes, so the second one's position wraps.
            "0104"
                + "06000209"
                + Max
                + "0400"
                + "070B0200"
                + "010100"
                + "010100"
                + "0C040400"
                + "00"
                + TwoFiles,
            // The encoded header's own pack position + 32 wraps.
            "17" + "06" + Big + "01090400" + CopyFolder + "00",
        };

    [Theory]
    [MemberData(nameof(Headers))]
    public void Wrapping_Pack_Position_Throws_InvalidFormatException(string header)
    {
        using var stream = CreateArchive(header);

        Assert.Throws<InvalidFormatException>(() =>
        {
            using var archive = ArchiveFactory.OpenArchive(stream);
            foreach (var entry in archive.Entries)
            {
                using var input = entry.OpenEntryStream();
                input.CopyTo(Stream.Null);
            }
        });
    }

    [Theory]
    [MemberData(nameof(Headers))]
    public async Task Wrapping_Pack_Position_Throws_InvalidFormatException_Async(string header)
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
            )
            {
                using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
                await input.CopyToAsync(Stream.Null, 81920, CancellationToken.None);
            }
        });
    }

    private static MemoryStream CreateArchive(string hexHeader)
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
        stream.Position = 0;
        return stream;
    }
}
