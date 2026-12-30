using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Crypto;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipCoderPropertiesTests : TestBase
{
    // A folder with the coder alone, which opens LZMA and LZMA2 directly over the packed stream.
    private const string Alone = "01";
    private const string AloneEnd = "0C0400";

    // A folder with a BCJ filter in front of the coder, which goes through the decoder registry.
    private const string BehindBcj = "02" + "0403030103";
    private const string BehindBcjEnd = "0001" + "0C040400";

    [Theory]
    // LZMA without properties, with none and with 4 bytes.
    [InlineData(Alone + "03030101" + AloneEnd)]
    [InlineData(Alone + "2303010100" + AloneEnd)]
    [InlineData(Alone + "23030101045D000010" + AloneEnd)]
    [InlineData(BehindBcj + "03030101" + BehindBcjEnd)]
    [InlineData(BehindBcj + "2303010100" + BehindBcjEnd)]
    // LZMA2 without properties and with none.
    [InlineData(Alone + "0121" + AloneEnd)]
    [InlineData(Alone + "212100" + AloneEnd)]
    [InlineData(BehindBcj + "0121" + BehindBcjEnd)]
    [InlineData(BehindBcj + "212100" + BehindBcjEnd)]
    // Delta without properties and with none.
    [InlineData(Alone + "0103" + AloneEnd)]
    [InlineData(Alone + "210300" + AloneEnd)]
    public void Missing_Coder_Properties_Throw_InvalidFormatException(string folder)
    {
        using var stream = CreateArchive(folder);
        using var archive = ArchiveFactory.OpenArchive(stream);
        var entry = Assert.Single(archive.Entries);

        Assert.Throws<InvalidFormatException>(() =>
        {
            using var input = entry.OpenEntryStream();
            input.CopyTo(Stream.Null);
        });
    }

    [Theory]
    [InlineData(Alone + "03030101" + AloneEnd)]
    [InlineData(BehindBcj + "2303010100" + BehindBcjEnd)]
    [InlineData(Alone + "212100" + AloneEnd)]
    [InlineData(BehindBcj + "0121" + BehindBcjEnd)]
    [InlineData(Alone + "0103" + AloneEnd)]
    public void Missing_Coder_Properties_Throw_InvalidFormatException_Reader(string folder)
    {
        using var stream = CreateArchive(folder);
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
    [InlineData(Alone + "03030101" + AloneEnd)]
    [InlineData(Alone + "2303010100" + AloneEnd)]
    [InlineData(Alone + "23030101045D000010" + AloneEnd)]
    [InlineData(BehindBcj + "03030101" + BehindBcjEnd)]
    [InlineData(BehindBcj + "2303010100" + BehindBcjEnd)]
    [InlineData(Alone + "0121" + AloneEnd)]
    [InlineData(Alone + "212100" + AloneEnd)]
    [InlineData(BehindBcj + "0121" + BehindBcjEnd)]
    [InlineData(BehindBcj + "212100" + BehindBcjEnd)]
    [InlineData(Alone + "0103" + AloneEnd)]
    [InlineData(Alone + "210300" + AloneEnd)]
    public async Task Missing_Coder_Properties_Throw_InvalidFormatException_Async(string folder)
    {
        using var stream = CreateArchive(folder);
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

    // AES without properties now reports them missing, as it already did for empty properties.
    [Theory]
    [InlineData(Alone + "0406F10701" + AloneEnd)]
    [InlineData(Alone + "2406F1070100" + AloneEnd)]
    public async Task Missing_Aes_Properties_Throw_InvalidFormatException(string folder)
    {
        var options = ReaderOptions.ForExternalStream with { Password = "password" };
        using (var stream = CreateArchive(folder))
        using (var archive = ArchiveFactory.OpenArchive(stream, options))
        {
            var entry = Assert.Single(archive.Entries);
            Assert.Throws<InvalidFormatException>(() =>
            {
                using var input = entry.OpenEntryStream();
                input.CopyTo(Stream.Null);
            });
        }

        using var asyncStream = new AsyncOnlyStream(CreateArchive(folder));
        await using var asyncArchive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            options,
            CancellationToken.None
        );
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await foreach (
                var entry in asyncArchive.EntriesAsync.WithCancellation(CancellationToken.None)
            )
            {
                using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
                await input.CopyToAsync(Stream.Null, 81920, CancellationToken.None);
            }
        });
    }

    [Theory]
    [InlineData("7Zip.LZMA.7z")]
    [InlineData("7Zip.LZMA2.7z")]
    [InlineData("7Zip.BCJ.7z")]
    [InlineData("7Zip.delta.7z")]
    [InlineData("7Zip.delta.distance.7z")]
    public async Task Valid_Coder_Properties_Read_Through_Short_Reads(string name)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, name);
        var expected = new Dictionary<string, byte[]>();
        using (var archive = ArchiveFactory.OpenArchive(path))
        {
            foreach (var entry in archive.Entries)
            {
                if (!entry.IsDirectory)
                {
                    using var input = entry.OpenEntryStream();
                    using var output = new MemoryStream();
                    input.CopyTo(output);
                    expected.Add(entry.Key!, output.ToArray());
                }
            }
        }
        Assert.NotEmpty(expected);

        using (var file = File.OpenRead(path))
        using (var archive = ArchiveFactory.OpenArchive(new ShortReadStream(file, 7)))
        {
            foreach (var entry in archive.Entries)
            {
                if (!entry.IsDirectory)
                {
                    using var input = entry.OpenEntryStream();
                    using var output = new MemoryStream();
                    input.CopyTo(output);
                    Assert.Equal(expected[entry.Key!], output.ToArray());
                }
            }
        }

        using var asyncFile = File.OpenRead(path);
        using var asyncStream = new AsyncOnlyStream(new ShortReadStream(asyncFile, 7));
        await using var asyncArchive = await ArchiveFactory.OpenAsyncArchive(
            asyncStream,
            cancellationToken: CancellationToken.None
        );
        await foreach (
            var entry in asyncArchive.EntriesAsync.WithCancellation(CancellationToken.None)
        )
        {
            if (!entry.IsDirectory)
            {
                using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
                using var output = new MemoryStream();
                await input.CopyToAsync(output, 81920, CancellationToken.None);
                Assert.Equal(expected[entry.Key!], output.ToArray());
            }
        }
    }

    // End of MainStreamsInfo, then FilesInfo with one file named "a".
    private const string Files = "00" + "05011105006100000000" + "00";

    // One 16 byte pack stream, one folder with the given coders and unpack sizes, and one file.
    private static MemoryStream CreateArchive(string hexFolder)
    {
        var hexHeader = "0104" + "060001091000" + "070B0100" + hexFolder + Files;
        var header = new byte[hexHeader.Length / 2];
        for (var i = 0; i < header.Length; i++)
        {
            header[i] = Convert.ToByte(hexHeader.Substring(2 * i, 2), 16);
        }
        var packedData = new byte[16];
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
