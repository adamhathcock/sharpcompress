using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Crypto;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipReaderFaultTests : TestBase
{
    private const int Size = 1000;

    // The LZMA coder declares 100 bytes, fewer than its data holds. The decoder fails after
    // returning them, while the entry still expects 1000 bytes.
    private const int ShortLzmaSize = 100;

    [Theory]
    [InlineData("LZMA", false)]
    [InlineData("LZMA", true)]
    [InlineData("BCJ", false)]
    [InlineData("BCJ", true)]
    [InlineData("BCJ2", false)]
    [InlineData("BCJ2", true)]
    public async Task Reader_Dispose_After_Data_Error_Keeps_Read_Exception(
        string folder,
        bool useAsync
    )
    {
        using var input = CreateArchive(folder);
        await AssertDisposeKeepsReadException<DataErrorException>(input, null, useAsync);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reader_Dispose_After_Wrong_Password_Keeps_Read_Exception(bool useAsync)
    {
        using var input = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "7Zip.LZMA.Aes.7z"));
        await AssertDisposeKeepsReadException<CryptographicException>(
            input,
            new ReaderOptions { Password = "wrong" },
            useAsync
        );
    }

    // A healthy partial read must still drain on dispose, so the next entry of the solid
    // folder starts at the right byte.
    [Theory]
    [InlineData("7Zip.BCJ.7z", false)]
    [InlineData("7Zip.BCJ.7z", true)]
    [InlineData("7Zip.BCJ2.7z", false)]
    [InlineData("7Zip.BCJ2.7z", true)]
    public async Task Reader_Dispose_After_Partial_Read_Drains_Entry(string name, bool useAsync)
    {
        var expected = File.ReadAllBytes(Path.Combine(ORIGINAL_FILES_PATH, "jpg", "test.jpg"));
        using var file = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, name));
        var buffer = new byte[10];
        using var output = new MemoryStream();
        if (useAsync)
        {
            // The 7z reader opens a folder decoder synchronously, so AsyncOnlyStream cannot be used.
            await using var archive = await ArchiveFactory.OpenAsyncArchive(
                new ShortReadStream(file, 7),
                cancellationToken: CancellationToken.None
            );
            await using var reader = await archive.ExtractAllEntriesAsync();
            while (await reader.MoveToNextEntryAsync())
            {
                if (reader.Entry.Key == "exe/test.exe")
                {
                    await using var partial = await reader.OpenEntryStreamAsync(
                        CancellationToken.None
                    );
                    Assert.True(await partial.ReadAsync(buffer, 0, buffer.Length) > 0);
                }
                else if (reader.Entry.Key == "jpg/test.jpg")
                {
                    await using var entry = await reader.OpenEntryStreamAsync(
                        CancellationToken.None
                    );
                    await entry.CopyToAsync(output, 81920, CancellationToken.None);
                }
            }
            Assert.False(reader.Cancelled);
        }
        else
        {
            using var archive = ArchiveFactory.OpenArchive(new ShortReadStream(file, 7));
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                if (reader.Entry.Key == "exe/test.exe")
                {
                    using var partial = reader.OpenEntryStream();
                    Assert.True(partial.Read(buffer, 0, buffer.Length) > 0);
                }
                else if (reader.Entry.Key == "jpg/test.jpg")
                {
                    using var entry = reader.OpenEntryStream();
                    entry.CopyTo(output);
                }
            }
            Assert.False(reader.Cancelled);
        }
        Assert.Equal(expected, output.ToArray());
    }

    private static async Task AssertDisposeKeepsReadException<TException>(
        Stream input,
        ReaderOptions? options,
        bool useAsync
    )
        where TException : Exception
    {
        if (useAsync)
        {
            await using var archive = await ArchiveFactory.OpenAsyncArchive(
                input,
                options,
                CancellationToken.None
            );
            await using var reader = await archive.ExtractAllEntriesAsync();
            while (await reader.MoveToNextEntryAsync() && reader.Entry.IsDirectory) { }
            var entry = await reader.OpenEntryStreamAsync(CancellationToken.None);
            await Assert.ThrowsAsync<TException>(() =>
                entry.CopyToAsync(Stream.Null, 81920, CancellationToken.None)
            );

            Assert.Null(await Record.ExceptionAsync(() => entry.DisposeAsync().AsTask()));
            Assert.True(reader.Cancelled);
        }
        else
        {
            using var archive = ArchiveFactory.OpenArchive(input, options);
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry() && reader.Entry.IsDirectory) { }
            var entry = reader.OpenEntryStream();
            Assert.Throws<TException>(() => entry.CopyTo(Stream.Null));

            Assert.Null(Record.Exception(entry.Dispose));
            Assert.True(reader.Cancelled);
        }
    }

    // One folder with a 1000 byte file. The LZMA coder declares only 100 bytes of output.
    // LZMA: the coder alone. BCJ: a BCJ filter in front of it. BCJ2: a BCJ2 decoder that reads
    // it as the main stream, with empty call and jump streams and a 5 byte range coder stream.
    private static MemoryStream CreateArchive(string folder)
    {
        var data = new byte[Size];
        for (var i = 0; i < data.Length; i++)
        {
            // Letters only, so neither filter finds a branch instruction.
            data[i] = (byte)('a' + (i * 7 + i / 13) % 26);
        }
        using var packed = new MemoryStream();
        byte[] properties;
        using (var encoder = LzmaStream.Create(new LzmaEncoderProperties(), false, packed))
        {
            properties = (byte[])encoder.Properties.Clone();
            encoder.Write(data, 0, data.Length);
        }
        var lzma = packed.ToArray();
        byte[] lzmaCoder = [0x23, 0x03, 0x01, 0x01, (byte)properties.Length, .. properties];

        byte[] packInfo;
        byte[] packedData;
        byte[] folderInfo;
        switch (folder)
        {
            case "LZMA":
                packInfo = [0x06, 0, 1, 0x09, .. Number(lzma.Length), 0];
                packedData = lzma;
                folderInfo = [1, .. lzmaCoder, 0x0C, .. Number(ShortLzmaSize)];
                break;
            case "BCJ":
                packInfo = [0x06, 0, 1, 0x09, .. Number(lzma.Length), 0];
                packedData = lzma;
                folderInfo =
                [
                    2,
                    0x04,
                    0x03,
                    0x03,
                    0x01,
                    0x03,
                    .. lzmaCoder,
                    // BCJ input 0 reads LZMA output 1.
                    0,
                    1,
                    0x0C,
                    .. Number(Size),
                    .. Number(ShortLzmaSize),
                ];
                break;
            case "BCJ2":
                packInfo = [0x06, 0, 4, 0x09, .. Number(lzma.Length), 0, 0, 5, 0];
                packedData = [.. lzma, 0, 0, 0, 0, 0];
                folderInfo =
                [
                    2,
                    0x14,
                    0x03,
                    0x03,
                    0x01,
                    0x1B,
                    4,
                    1,
                    .. lzmaCoder,
                    // BCJ2 input 0 reads LZMA output 1. Pack streams feed the LZMA input (4)
                    // and BCJ2 inputs 1 to 3.
                    0,
                    1,
                    4,
                    1,
                    2,
                    3,
                    0x0C,
                    .. Number(Size),
                    .. Number(ShortLzmaSize),
                ];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(folder));
        }

        byte[] header =
        [
            0x01,
            0x04,
            .. packInfo,
            0x07,
            0x0B,
            1,
            0,
            .. folderInfo,
            0,
            0,
            // One file named "a".
            .. Hex("0501110500610000000000"),
        ];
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

    private static byte[] Number(int value)
    {
        using var stream = new MemoryStream();
        stream.WriteEncodedUInt64((ulong)value);
        return stream.ToArray();
    }

    private static byte[] Hex(string hex)
    {
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
        }
        return bytes;
    }
}
