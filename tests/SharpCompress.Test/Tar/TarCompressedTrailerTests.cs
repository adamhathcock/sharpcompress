using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Providers;
using SharpCompress.Readers;
using SharpCompress.Readers.Tar;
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

        using var source = new MemoryStream(data);
        using var forward = new ForwardOnlyStream(source);
        var extracted = 0;
        if (async)
        {
            using var asyncStream = new AsyncOnlyStream(forward, disposeStream: false);
            await using var reader = await ReaderFactory.OpenAsyncReader(
                asyncStream,
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            await Assert.ThrowsAnyAsync<SharpCompressException>(async () =>
            {
                while (await reader.MoveToNextEntryAsync(CancellationToken.None))
                {
                    if (!reader.Entry.IsDirectory)
                    {
                        await reader.WriteEntryToAsync(Stream.Null, CancellationToken.None);
                        extracted++;
                    }
                }
            });
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(forward, ReaderOptions.ForExternalStream);
            Assert.ThrowsAny<SharpCompressException>(() =>
            {
                while (reader.MoveToNextEntry())
                {
                    if (!reader.Entry.IsDirectory)
                    {
                        reader.WriteEntryTo(Stream.Null);
                        extracted++;
                    }
                }
            });
        }
        Assert.Equal(3, extracted);
        Assert.True(forward.CanRead);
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
        using var source = new MemoryStream(data);
        using var stream = new ForwardOnlyStream(source);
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

        Assert.False(stream.CanRead);
        Assert.True(entries > 0, $"{type}: no entries");
    }

    [Theory]
    [InlineData(false, 1 << 20)]
    [InlineData(true, 1 << 20)]
    [InlineData(false, (1 << 20) + 1)]
    [InlineData(true, (1 << 20) + 1)]
    [InlineData(false, 4 << 20)]
    [InlineData(true, 4 << 20)]
    public async Task GZip_Validates_Through_The_Exact_Trailing_Limit(bool async, int tail)
    {
        // One directory and the first zero block, followed by exactly 'tail' bytes.
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionMode.Compress))
        {
            using var tar = CreateDecoder(tail);
            tar.CopyTo(gzip);
        }
        var data = compressed.ToArray();
        data[data.Length - 8] ^= 0x01;

        if (async)
        {
            using var asyncStream = new AsyncOnlyStream(new MemoryStream(data));
            await using var reader = await ReaderFactory.OpenAsyncReader(
                asyncStream,
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            Assert.True(await reader.MoveToNextEntryAsync());
            if (tail == 1 << 20)
            {
                await Assert.ThrowsAsync<ZlibException>(async () =>
                    await reader.MoveToNextEntryAsync()
                );
            }
            else
            {
                Assert.False(await reader.MoveToNextEntryAsync());
            }
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(
                new MemoryStream(data),
                ReaderOptions.ForExternalStream
            );
            Assert.True(reader.MoveToNextEntry());
            if (tail == 1 << 20)
            {
                Assert.Throws<ZlibException>(() => reader.MoveToNextEntry());
            }
            else
            {
                Assert.False(reader.MoveToNextEntry());
            }
        }
    }

    [Theory]
    [InlineData(false, 1 << 20)]
    [InlineData(true, 1 << 20)]
    [InlineData(false, 2 << 20)]
    [InlineData(true, 2 << 20)]
    public async Task Trailer_Read_Probes_At_Most_One_Byte_Past_Limit(bool async, int tail)
    {
        var decoder = CreateDecoder(tail);
        using var source = new MemoryStream();
        var reader = CreateReader(source, decoder);
        if (async)
        {
            await using (reader)
            {
                Assert.True(await reader.MoveToNextEntryAsync());
                Assert.False(await reader.MoveToNextEntryAsync());
                Assert.Equal(1, decoder.Disposals);
            }
        }
        else
        {
            using (reader)
            {
                Assert.True(reader.MoveToNextEntry());
                Assert.False(reader.MoveToNextEntry());
                Assert.Equal(1, decoder.Disposals);
            }
        }
        Assert.Equal(1, decoder.Disposals);
        Assert.Equal(Math.Min(tail, (1 << 20) + 1), decoder.TailBytes);
        Assert.InRange(decoder.MaxTailRequest, 1, 16 * 1024);
        Assert.Equal(tail == 1 << 20, decoder.SawEof);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Early_Stop_Releases_Decoder_Without_Draining(bool async)
    {
        var decoder = CreateDecoder(512);
        using var source = new MemoryStream();
        var reader = CreateReader(source, decoder);
        if (async)
        {
            await using (reader)
            {
                Assert.True(await reader.MoveToNextEntryAsync());
            }
        }
        else
        {
            using (reader)
            {
                Assert.True(reader.MoveToNextEntry());
            }
        }
        Assert.Equal(1, decoder.Disposals);
        Assert.Equal(0, decoder.TailBytes);
        Assert.True(source.CanRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Trailer_Read_Failure_Survives_Decoder_Disposal(bool async)
    {
        var decoder = CreateDecoder(512);
        decoder.FailReadAndDispose = true;
        using var source = new MemoryStream();
        var reader = CreateReader(source, decoder);
        if (async)
        {
            await using (reader)
            {
                Assert.True(await reader.MoveToNextEntryAsync());
                await Assert.ThrowsAsync<IOException>(async () =>
                    await reader.MoveToNextEntryAsync()
                );
            }
        }
        else
        {
            using (reader)
            {
                Assert.True(reader.MoveToNextEntry());
                Assert.Throws<IOException>(() => reader.MoveToNextEntry());
            }
        }
        Assert.Equal(1, decoder.Disposals);
    }

    [Fact]
    public async Task Trailer_Read_Uses_The_Final_Move_Token()
    {
        using var cancellation = new CancellationTokenSource();
        var decoder = CreateDecoder(65536);
        decoder.CancelDuringRead = cancellation;
        using var source = new MemoryStream();
        await using (var reader = CreateReader(source, decoder))
        {
            Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await reader.MoveToNextEntryAsync(cancellation.Token)
            );
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Equal(cancellation.Token, decoder.TailToken);
            Assert.Equal(1, decoder.Disposals);
        }
        Assert.Equal(1, decoder.Disposals);
    }

    [Theory]
    [InlineData(CompressionType.LZip)]
    [InlineData(CompressionType.Lzw)]
    public async Task Unchecked_Wrappers_Are_Released_Without_Trailing_Reads(CompressionType type)
    {
        var decoder = CreateDecoder(512);
        using var source = new MemoryStream();
        await using (var reader = CreateReader(source, decoder, type))
        {
            Assert.True(await reader.MoveToNextEntryAsync());
            Assert.False(await reader.MoveToNextEntryAsync());
        }
        Assert.Equal(0, decoder.TailBytes);
        Assert.Equal(1, decoder.Disposals);
    }

    private static TarReader CreateReader(
        Stream source,
        TrackingDecoder decoder,
        CompressionType type = CompressionType.GZip
    ) =>
        new(
            source,
            ReaderOptions.ForExternalStream with
            {
                Providers = CompressionProviderRegistry.Default.With(
                    new TestProvider(type, decoder)
                ),
            },
            type
        );

    private static TrackingDecoder CreateDecoder(int tail)
    {
        // Keep the fixture's first directory header, then a zero end block and a known tail.
        var data = new byte[1024 + tail];
        using var input = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));
        input.ReadExact(data, 0, 512);
        return new TrackingDecoder(data);
    }

    private sealed class TestProvider(CompressionType type, Stream decoder)
        : CompressionProviderBase
    {
        public override CompressionType CompressionType => type;
        public override bool SupportsCompression => false;
        public override bool SupportsDecompression => true;

        public override Stream CreateCompressStream(Stream destination, int compressionLevel) =>
            throw new NotSupportedException();

        public override Stream CreateDecompressStream(Stream source) => decoder;
    }

    private sealed class TrackingDecoder(byte[] data) : MemoryStream(data)
    {
        public int Disposals { get; private set; }
        public int TailBytes { get; private set; }
        public int MaxTailRequest { get; private set; }
        public bool SawEof { get; private set; }
        public bool FailReadAndDispose { get; set; }
        public CancellationTokenSource? CancelDuringRead { get; set; }
        public CancellationToken TailToken { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position < 1024)
            {
                return base.Read(buffer, offset, count);
            }
            if (FailReadAndDispose)
            {
                throw new IOException("Trailer read failed.");
            }
            MaxTailRequest = Math.Max(MaxTailRequest, count);
            var read = base.Read(buffer, offset, count);
            TailBytes += read;
            SawEof = read == 0;
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            if (Position >= 1024)
            {
                TailToken = cancellationToken;
                CancelDuringRead?.Cancel();
            }
            return Task.FromResult(Read(buffer, offset, count));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Disposals++;
            if (FailReadAndDispose)
            {
                throw new InvalidOperationException("Decoder disposal failed.");
            }
        }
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
