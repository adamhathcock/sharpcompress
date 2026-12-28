using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Tar;

/// <summary>
/// A compressed TAR is checked against its compressed stream's trailer (CRC, sizes) when the
/// reader reaches the end of the archive, not when it stops early.
/// </summary>
public class TarCompressedTrailerTests : TestBase
{
    public static TheoryData<string, CompressionType, bool> CompressedTars =>
        new()
        {
            { "Tar.tar.gz", CompressionType.GZip, false },
            { "Tar.tar.gz", CompressionType.GZip, true },
            { "Tar.tar.bz2", CompressionType.BZip2, false },
            { "Tar.tar.bz2", CompressionType.BZip2, true },
            { "Tar.tar.xz", CompressionType.Xz, false },
            { "Tar.tar.xz", CompressionType.Xz, true },
            { "Tar.tar.zst", CompressionType.ZStandard, false },
            { "Tar.tar.zst", CompressionType.ZStandard, true },
            { "Tar.tar.lz", CompressionType.LZip, false },
            { "Tar.tar.lz", CompressionType.LZip, true },
        };

    // LZipStream skips its own trailer check when the source is a SharpCompressStream (as it
    // is under TarReader), so a corrupt .tar.lz trailer is not detected yet.
    public static TheoryData<string, CompressionType, bool> CheckedTars =>
        new()
        {
            { "Tar.tar.gz", CompressionType.GZip, false },
            { "Tar.tar.gz", CompressionType.GZip, true },
            { "Tar.tar.bz2", CompressionType.BZip2, false },
            { "Tar.tar.bz2", CompressionType.BZip2, true },
            { "Tar.tar.xz", CompressionType.Xz, false },
            { "Tar.tar.xz", CompressionType.Xz, true },
            { "Tar.tar.zst", CompressionType.ZStandard, false },
            { "Tar.tar.zst", CompressionType.ZStandard, true },
        };

    [Theory]
    [MemberData(nameof(CheckedTars))]
    public async Task Tar_Reader_Rejects_Corrupt_Compressed_Trailer(
        string fileName,
        CompressionType type,
        bool async
    )
    {
        var data = CorruptTrailer(fileName, type);

        if (async)
        {
            using var asyncStream = new AsyncOnlyStream(new MemoryStream(data));
            await Assert.ThrowsAnyAsync<SharpCompressException>(async () =>
            {
                await using var reader = await ReaderFactory.OpenAsyncReader(
                    asyncStream,
                    ReaderOptions.ForExternalStream,
                    CancellationToken.None
                );
                while (await reader.MoveToNextEntryAsync(CancellationToken.None)) { }
            });
        }
        else
        {
            using var stream = new MemoryStream(data);
            var options = ReaderOptions.ForExternalStream;
            Assert.ThrowsAny<SharpCompressException>(() =>
            {
                using var reader = ReaderFactory.OpenReader(stream, options);
                while (reader.MoveToNextEntry()) { }
            });
        }
    }

    [Theory]
    [MemberData(nameof(CompressedTars))]
    public async Task Tar_Reader_Stopping_Early_Does_Not_Check_Compressed_Trailer(
        string fileName,
        CompressionType type,
        bool async
    )
    {
        var data = CorruptTrailer(fileName, type);

        if (async)
        {
            using var asyncStream = new AsyncOnlyStream(new MemoryStream(data));
            await using var reader = await ReaderFactory.OpenAsyncReader(
                asyncStream,
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
        }
        else
        {
            using var stream = new MemoryStream(data);
            using var reader = ReaderFactory.OpenReader(stream, ReaderOptions.ForExternalStream);
            Assert.True(reader.MoveToNextEntry());
        }
    }

    [Theory]
    [MemberData(nameof(CompressedTars))]
    public async Task Tar_Reader_Reads_Valid_Compressed_Tar_To_End_And_Keeps_Source_Open(
        string fileName,
        CompressionType type,
        bool async
    )
    {
        var data = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, fileName));
        using var stream = new MemoryStream(data);
        var options = new ReaderOptions { LeaveStreamOpen = false };
        var entries = 0;

        if (async)
        {
            var asyncReader = await ReaderFactory.OpenAsyncReader(
                stream,
                options,
                CancellationToken.None
            );
            while (await asyncReader.MoveToNextEntryAsync(CancellationToken.None))
            {
                entries++;
            }
            // The trailer check disposes only the decompressor, not the reader's source.
            Assert.True(stream.CanRead);
            await asyncReader.DisposeAsync();
        }
        else
        {
            var reader = ReaderFactory.OpenReader(stream, options);
            while (reader.MoveToNextEntry())
            {
                entries++;
            }
            Assert.True(stream.CanRead);
            reader.Dispose();
        }

        Assert.True(entries > 0, $"{type}: no entries");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Reader_Does_Not_Decompress_A_Long_Tail_After_The_End_Marker(bool async)
    {
        // A valid TAR followed by 4 MiB of zeros inside the same gzip member, with a corrupt
        // CRC. Reading that tail to reach the trailer would let a decompression bomb appended
        // after the end-of-archive marker cost unbounded CPU, so the reader stops at 1 MiB and
        // leaves the trailer unchecked.
        var tar = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionMode.Compress))
        {
            gzip.Write(tar, 0, tar.Length);
            var zeros = new byte[4 << 20];
            gzip.Write(zeros, 0, zeros.Length);
        }
        var data = compressed.ToArray();
        data[data.Length - 8] ^= 0x01;

        var entries = 0;
        if (async)
        {
            using var asyncStream = new AsyncOnlyStream(new MemoryStream(data));
            await using var reader = await ReaderFactory.OpenAsyncReader(
                asyncStream,
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            while (await reader.MoveToNextEntryAsync(CancellationToken.None))
            {
                entries++;
            }
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(
                new MemoryStream(data),
                ReaderOptions.ForExternalStream
            );
            while (reader.MoveToNextEntry())
            {
                entries++;
            }
        }
        Assert.True(entries > 0);
    }

    /// <summary>
    /// Flips one bit of the integrity check that ends each fixture's compressed stream.
    /// </summary>
    private static byte[] CorruptTrailer(string fileName, CompressionType type)
    {
        var data = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, fileName));
        var index = type switch
        {
            // GZIP trailer: CRC32, then the input size.
            CompressionType.GZip => data.Length - 8,
            // The combined stream CRC is the last 32 bits before the final byte's padding.
            CompressionType.BZip2 => data.Length - 2,
            // The last block's check comes right before the index; the footer gives its size.
            CompressionType.Xz => XzIndexOffset(data) - 1,
            // The fixture's frame ends with its 4-byte content checksum.
            CompressionType.ZStandard => data.Length - 1,
            // LZip member trailer: CRC32, data size, member size.
            CompressionType.LZip => data.Length - 20,
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
        data[index] ^= 0x01;
        return data;
    }

    private static int XzIndexOffset(byte[] data)
    {
        // Stream footer: CRC32, backward size, stream flags, "YZ".
        var backwardSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(data.Length - 8));
        return data.Length - 12 - (int)((backwardSize + 1) * 4);
    }
}
