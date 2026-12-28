using System;
using System.IO;
using System.Linq;
using System.Text;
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Copy_Folders_Without_SubStreamsInfo_Extract_Independently(
        bool externalMetadata,
        bool parallel
    )
    {
        var options = new ReaderOptions { EnableParallelism = parallel };
        string[] names = ["alpha", "beta", "empty"];
        byte[][] contents =
        [
            [1, 2, 3],
            [4, 5, 6, 7, 8],
            [],
        ];
        using (var stream = CreateCopyArchive(externalMetadata))
        using (var archive = ArchiveFactory.OpenArchive(stream, options))
        {
            var index = 0;
            foreach (var entry in archive.Entries)
            {
                Assert.Equal(names[index], entry.Key);
                using var input = entry.OpenEntryStream();
                using var output = new MemoryStream();
                input.CopyTo(output);
                Assert.Equal(contents[index++], output.ToArray());
            }
            Assert.Equal(names.Length, index);
        }

        using var source = CreateCopyArchive(externalMetadata);
        using var asyncStream = new AsyncOnlyStream(source, disposeStream: false);
        await using var asyncArchive = await ArchiveFactory.OpenAsyncArchive(asyncStream, options);
        var asyncIndex = 0;
        await foreach (var entry in asyncArchive.EntriesAsync)
        {
            Assert.Equal(names[asyncIndex], entry.Key);
            using var input = await entry.OpenEntryStreamAsync(CancellationToken.None);
            using var output = new MemoryStream();
            await input.CopyToAsync(output, 81920, CancellationToken.None);
            Assert.Equal(contents[asyncIndex++], output.ToArray());
        }
        Assert.Equal(names.Length, asyncIndex);
    }

    private static MemoryStream CreateCopyArchive(bool externalMetadata)
    {
        var names = Encoding.Unicode.GetBytes("alpha\0beta\0empty\0");
        // External attributes and names have different sizes so reusing pack index 0
        // for the second metadata folder would truncate the names.
        byte[] attributes = [32, 0, 0, 0, 32, 0, 0, 0, 32, 0, 0, 0];
        byte[] metadata = externalMetadata ? [.. attributes, .. names] : [];
        byte[] additional = externalMetadata
            ? [0x03, .. CopyFolders(0, (byte)attributes.Length, (byte)names.Length)]
            : [];
        byte[] properties = externalMetadata
            ? [0x11, 2, 1, 1, 0x15, 3, 1, 1, 0]
            : [0x11, (byte)(names.Length + 1), 0, .. names];
        byte[] header =
        [
            0x01,
            .. additional,
            0x04,
            .. CopyFolders((byte)metadata.Length, 3, 5),
            0x05,
            3,
            0x0E,
            1,
            0x20,
            0x0F,
            1,
            0x20, // third entry is an empty file
            .. properties,
            0,
            0,
        ];
        return CreateArchive(header, [.. metadata, 1, 2, 3, 4, 5, 6, 7, 8]);
    }

    // All sizes fit in single-byte 7z integers. Each Copy folder defaults to one stream.
    private static byte[] CopyFolders(byte offset, byte first, byte second) =>
        [
            0x06,
            offset,
            2,
            0x09,
            first,
            second,
            0, // PackInfo
            0x07,
            0x0B,
            2,
            0,
            1,
            1,
            0,
            1,
            1,
            0, // UnpackInfo: two Copy coders
            0x0C,
            first,
            second,
            0,
            0, // CodersUnpackSize, End, End
        ];

    private static MemoryStream CreateArchive(string hexHeader)
    {
        var header = new byte[hexHeader.Length / 2];
        for (var i = 0; i < header.Length; i++)
        {
            header[i] = Convert.ToByte(hexHeader.Substring(2 * i, 2), 16);
        }
        return CreateArchive(header, []);
    }

    private static MemoryStream CreateArchive(byte[] header, byte[] packedData)
    {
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
