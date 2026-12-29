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

public class SevenZipCoderInputCountTests
{
    // One folder with one coder that declares two inputs (pack streams 0 and 1) and a 4 byte output.
    [Theory]
    // Copy
    [InlineData("01040600020904010007" + "0B010001" + "11000201" + "0001" + "0C0400" + Files)]
    // LZMA, 5 byte properties
    [InlineData(
        "01040600020904010007" + "0B010001" + "330301010201055D00001000" + "0001" + "0C0400" + Files
    )]
    public void Coder_With_Two_Inputs_Throws_InvalidFormatException(string header)
    {
        using var stream = CreateArchive(header);
        using var archive = ArchiveFactory.OpenArchive(stream);
        var entry = Assert.Single(archive.Entries);

        Assert.Throws<InvalidFormatException>(() =>
        {
            using var input = entry.OpenEntryStream();
            input.CopyTo(Stream.Null);
        });
    }

    [Theory]
    [InlineData("01040600020904010007" + "0B010001" + "11000201" + "0001" + "0C0400" + Files)]
    [InlineData(
        "01040600020904010007" + "0B010001" + "330301010201055D00001000" + "0001" + "0C0400" + Files
    )]
    public void Coder_With_Two_Inputs_Throws_InvalidFormatException_Reader(string header)
    {
        using var stream = CreateArchive(header);
        using var archive = ArchiveFactory.OpenArchive(stream);
        using var reader = archive.ExtractAllEntries();
        Assert.True(reader.MoveToNextEntry());

        Assert.Throws<InvalidFormatException>(() =>
        {
            using var input = reader.OpenEntryStream();
            input.CopyTo(Stream.Null);
        });
    }

    [Theory]
    [InlineData("01040600020904010007" + "0B010001" + "11000201" + "0001" + "0C0400" + Files)]
    [InlineData(
        "01040600020904010007" + "0B010001" + "330301010201055D00001000" + "0001" + "0C0400" + Files
    )]
    public async Task Coder_With_Two_Inputs_Throws_InvalidFormatException_Async(string header)
    {
        using var stream = CreateArchive(header);
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        await using var archive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            cancellationToken: CancellationToken.None
        );

        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await foreach (
                var entry in archive.EntriesAsync.WithCancellation(CancellationToken.None)
            )
            {
                using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
                await input.CopyToAsync(Stream.Null, 81920, CancellationToken.None);
            }
        });
    }

    // End of MainStreamsInfo, then FilesInfo with one file named "a".
    private const string Files = "00" + "05011105006100000000" + "00";

    private static MemoryStream CreateArchive(string hexHeader)
    {
        var header = new byte[hexHeader.Length / 2];
        for (var i = 0; i < header.Length; i++)
        {
            header[i] = Convert.ToByte(hexHeader.Substring(2 * i, 2), 16);
        }
        byte[] packedData = [(byte)'A', (byte)'B', (byte)'C', (byte)'D', 0];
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
