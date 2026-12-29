using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.PPMd;
using SharpCompress.Crypto;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipPpmdPropertiesTests
{
    [Theory]
    // Order 0, 1, 65 and 255 with 16 MiB.
    [InlineData("0000000001")]
    [InlineData("0100000001")]
    [InlineData("4100000001")]
    [InlineData("FF00000001")]
    // Order 6 with 1, 12 and 2047 bytes.
    [InlineData("0601000000")]
    [InlineData("060C000000")]
    [InlineData("06FF070000")]
    // The 2 byte ZIP form, and too short.
    [InlineData("0600")]
    [InlineData("06000000")]
    [InlineData("")]
    public void Invalid_Ppmd_Properties_Throw_InvalidFormatException(string properties)
    {
        using var stream = CreateArchive(properties);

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
    [InlineData("0000000001")]
    [InlineData("4100000001")]
    [InlineData("0601000000")]
    [InlineData("0600")]
    public async Task Invalid_Ppmd_Properties_Throw_InvalidFormatException_Async(string properties)
    {
        using var stream = CreateArchive(properties);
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

    [Theory]
    [InlineData(2, 2048)]
    [InlineData(64, 2048)]
    [InlineData(6, 16 << 20)]
    public void Ppmd_Properties_At_The_Limits_Are_Accepted(byte order, int memory)
    {
        var properties = new PpmdProperties([
            order,
            (byte)memory,
            (byte)(memory >> 8),
            (byte)(memory >> 16),
            (byte)(memory >> 24),
        ]);

        Assert.Equal(PpmdVersion.H7Z, properties.Version);
        Assert.Equal(order, properties.ModelOrder);
        Assert.Equal(memory, properties.AllocatorSize);
    }

    // Order 32, 16 MiB. The model decodes its end mark (-1) at the first symbol.
    private const string EndMarkData = "00FF00FF0000";
    private const string NonzeroEndMarkData = "00FF00FF0001";

    // Order 6, 1 MiB. The range coder starts with Code = 0xFFFFFFFF, which no encoder writes,
    // so the first symbol is a data error (-2).
    private const string DataErrorData = "00FFFFFFFFDF7A0EA0";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Ppmd_Stays_At_End_After_End_Mark(int mode)
    {
        using var stream = await CreatePpmdStream("2000000001", EndMarkData, mode > 0);
        var buffer = new byte[1000];

        // Without the fix the second read decodes again on the finished model and divides by zero.
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(0, await Read(stream, buffer, mode));
        }
    }

    [Theory]
    [InlineData(0, DataErrorData)]
    [InlineData(1, DataErrorData)]
    [InlineData(2, DataErrorData)]
    [InlineData(0, NonzeroEndMarkData)]
    [InlineData(1, NonzeroEndMarkData)]
    [InlineData(2, NonzeroEndMarkData)]
    public async Task Ppmd_Data_Error_Throws_And_Repeats(int mode, string data)
    {
        using var stream = await CreatePpmdStream("0600001000", data, mode > 0);
        var buffer = new byte[1000];

        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<DataErrorException>(() => Read(stream, buffer, mode));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Encrypted_Ppmd_Invalid_End_Mark_Preserves_Data_Error(int mode)
    {
        using var stream = CreateArchive("0600001000", Hex(NonzeroEndMarkData));
        using var archive = ArchiveFactory.OpenArchive(
            stream,
            new ReaderOptions { Password = "test" }
        );
        var entry = Assert.Single(archive.Entries);
        using var input = entry.OpenEntryStream();
        var error = await Assert.ThrowsAsync<CryptographicException>(() =>
            Read(input, new byte[64], mode)
        );
        Assert.IsType<DataErrorException>(error.InnerException);
    }

    private static async Task<PpmdStream> CreatePpmdStream(
        string properties,
        string data,
        bool useAsync
    )
    {
        var input = new MemoryStream(Hex(data));
        return useAsync
            ? await PpmdStream.CreateAsync(
                new PpmdProperties(Hex(properties)),
                input,
                false,
                CancellationToken.None
            )
            : PpmdStream.Create(new PpmdProperties(Hex(properties)), input, false);
    }

    // 0: Read, 1: ReadAsync(byte[]), 2: ReadAsync(Memory<byte>) where the runtime has it.
    private static async Task<int> Read(Stream stream, byte[] buffer, int mode)
    {
        if (mode == 0)
        {
            return stream.Read(buffer, 0, buffer.Length);
        }
#if !LEGACY_DOTNET
        if (mode == 2)
        {
            return await stream.ReadAsync(buffer.AsMemory(), CancellationToken.None);
        }
#endif
        return await stream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None);
    }

    // One PPMd folder with one 64 byte file and a single 16-byte packed block.
    private static MemoryStream CreateArchive(string hexProperties, byte[]? encryptedInput = null)
    {
        var properties = Hex(hexProperties);
        byte[] coder = [0x23, 0x03, 0x04, 0x01, (byte)properties.Length, .. properties];
        byte[] folder = [1, .. coder, 0x0C, 64];
        var packedData = new byte[16];
        if (encryptedInput is not null)
        {
            using var output = new MemoryStream(packedData);
            using var aes = SevenZipAesEncryption
                .Create("test")
                .CreateEncoder(output, out var info);
            aes.Write(encryptedInput, 0, encryptedInput.Length);
            aes.Finish();
            // Bind the AES output to the PPMd input, then give both unpack sizes.
            folder =
            [
                2,
                .. Hex("2406F10701"),
                (byte)info.Length,
                .. info,
                .. coder,
                1,
                0,
                0x0C,
                (byte)encryptedInput.Length,
                64,
            ];
        }
        byte[] header =
        [
            0x01,
            0x04,
            .. Hex("06000109100007"),
            0x0B,
            1,
            0,
            .. folder,
            0,
            0,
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
