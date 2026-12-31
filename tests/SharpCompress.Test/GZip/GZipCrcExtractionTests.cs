using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.GZip;
using SharpCompress.Common;
using SharpCompress.Providers.System;
using SharpCompress.Readers;
using SharpCompress.Readers.GZip;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.GZip;

public class GZipCrcExtractionTests : TestBase
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Direct_Reader_Validates_Trailer_Only_On_Full_Read(bool complete)
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new MemoryStream(ReadCorruptedGZipTrailer(corruptCrc: true));
        await using var reader = await GZipReader.OpenAsyncReader(
            source,
            ReaderOptions.ForExternalStream
        );
        Assert.True(await reader.MoveToNextEntryAsync(token));
        await using var input = await reader.OpenEntryStreamAsync(token);
        Assert.Equal(1, await input.ReadAsync(new byte[1], 0, 1, token));
        if (complete)
        {
            await Assert.ThrowsAsync<InvalidFormatException>(() =>
                input.CopyToAsync(Stream.Null, 8192, token)
            );
        }
    }

    [Theory]
    [InlineData(200_000, false, false, null)]
    [InlineData(200_000, true, false, null)]
    [InlineData(1, true, false, null)]
    [InlineData(1, false, true, null)]
    [InlineData(200_000, true, true, null)]
    [InlineData(200_000, false, false, "CRC mismatch")]
    [InlineData(1, true, true, "CRC mismatch")]
    [InlineData(200_000, true, false, "Size mismatch")]
    [InlineData(1, false, false, null, 2)]
    [InlineData(1, true, true, null, 2)]
    public async Task ReaderFactory_NonSeekable_FlatGZip_Validates_Trailer(
        int size,
        bool leaveOpen,
        bool systemProvider,
        string? expectedError,
        int members = 1
    )
    {
        // Random data keeps the large entries beyond the format detection buffer.
        var source = new byte[size];
        new Random(1).NextBytes(source);
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionMode.Compress, true))
        {
            gzip.Write(source, 0, source.Length);
        }
        var bytes = compressed.ToArray();
        switch (expectedError)
        {
            case "CRC mismatch":
                bytes[bytes.Length - 8] ^= 1;
                break;
            case "Size mismatch":
                bytes[bytes.Length - 4] ^= 1;
                break;
        }
        bytes = Enumerable.Repeat(bytes, members).SelectMany(x => x).ToArray();
        source = Enumerable.Repeat(source, members).SelectMany(x => x).ToArray();
        var options = new ReaderOptions { LeaveStreamOpen = leaveOpen };
        if (systemProvider)
        {
            options.Providers = options.Providers.With(new SystemDeflateCompressionProvider());
        }

        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());
        using var input = new ForwardOnlyStream(new MemoryStream(bytes));
        using (var reader = ReaderFactory.OpenReader(input, options))
        {
            Assert.True(reader.MoveToNextEntry());
            Assert.Equal(0, reader.Entry.Size);
            Assert.Null(reader.Entry.Crc);
            if (expectedError is null)
            {
                reader.WriteEntryToFile(destination);
                Assert.Equal(source, File.ReadAllBytes(destination));
            }
            else
            {
                var error = Assert.Throws<InvalidFormatException>(() =>
                    reader.WriteEntryToFile(destination)
                );
                Assert.Contains(expectedError, error.Message);
            }
        }
        Assert.Equal(leaveOpen, input.CanRead);

        var asyncDestination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());
        using var asyncInput = new ForwardOnlyStream(new MemoryStream(bytes));
        var token = CancellationToken.None;
        await using (var reader = await ReaderFactory.OpenAsyncReader(asyncInput, options, token))
        {
            Assert.True(await reader.MoveToNextEntryAsync(token));
            Assert.Equal(0, reader.Entry.Size);
            Assert.Null(reader.Entry.Crc);
            if (expectedError is null)
            {
                await reader.WriteEntryToFileAsync(asyncDestination, cancellationToken: token);
                Assert.Equal(source, File.ReadAllBytes(asyncDestination));
            }
            else
            {
                var error = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
                    await reader.WriteEntryToFileAsync(asyncDestination, cancellationToken: token)
                );
                Assert.Contains(expectedError, error.Message);
            }
        }
        Assert.Equal(leaveOpen, asyncInput.CanRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GZipReader_Async_Only_NonSeekable_Validates_Fragmented_Trailer(bool corrupt)
    {
        var bytes = corrupt
            ? ReadCorruptedGZipTrailer(true)
            : File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
        using var fragmented = new ShortReadStream(
            new MemoryStream(bytes),
            maxReadSize: 7,
            seekable: false
        );
        using var input = new AsyncOnlyStream(fragmented, disposeStream: false);
        await using var reader = await GZipReader.OpenAsyncReader(
            input,
            new ReaderOptions { LeaveStreamOpen = true },
            CancellationToken.None
        );
        Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());
        if (corrupt)
        {
            await Assert.ThrowsAsync<InvalidFormatException>(async () =>
                await reader.WriteEntryToFileAsync(
                    destination,
                    cancellationToken: CancellationToken.None
                )
            );
        }
        else
        {
            await reader.WriteEntryToFileAsync(
                destination,
                cancellationToken: CancellationToken.None
            );
            Assert.Equal(
                File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar")),
                File.ReadAllBytes(destination)
            );
        }
    }

    [Fact]
    public void GZipArchive_WriteToFile_Throws_On_Crc_Mismatch()
    {
        using var stream = new MemoryStream(ReadCorruptedGZipTrailer(corruptCrc: true));
        using var archive = GZipArchive.OpenArchive(stream);
        var entry = archive.Entries.Single();
        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());

        Assert.Throws<InvalidFormatException>(() => entry.WriteToFile(destination));
    }

    [Fact]
    public void GZipArchive_WriteToFile_Throws_On_Size_Mismatch()
    {
        using var stream = new MemoryStream(ReadCorruptedGZipTrailer(corruptCrc: false));
        using var archive = GZipArchive.OpenArchive(stream);
        var entry = archive.Entries.Single();
        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());

        Assert.Throws<InvalidFormatException>(() => entry.WriteToFile(destination));
    }

    [Fact]
    public void GZipReader_WriteEntryToFile_Throws_On_NonSeekable_Crc_Mismatch()
    {
        using var stream = new MemoryStream(ReadCorruptedGZipTrailer(corruptCrc: true));
        using var nonSeekableStream = new ForwardOnlyStream(stream);
        using var reader = GZipReader.OpenReader(nonSeekableStream);
        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());

        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidFormatException>(() => reader.WriteEntryToFile(destination));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GZipReader_Reports_Truncated_Data_When_CheckCrc_Is_False(
        bool useAsync,
        bool writeToFile
    )
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
        using var stream = new MemoryStream(bytes, 0, bytes.Length / 2);
        var options = ReaderOptions.ForExternalStream with { CheckCrc = false };
        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());

        if (useAsync)
        {
            await using var reader = await GZipReader.OpenAsyncReader(stream, options, token);
            Assert.True(await reader.MoveToNextEntryAsync(token));
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
            {
                if (writeToFile)
                {
                    await reader.WriteEntryToFileAsync(destination, cancellationToken: token);
                    return;
                }
                await using var entry = await reader.OpenEntryStreamAsync(token);
                await entry.CopyToAsync(Stream.Null, 81920, token);
            });
        }
        else
        {
            using var reader = GZipReader.OpenReader(stream, options);
            Assert.True(reader.MoveToNextEntry());
            Assert.Throws<IncompleteArchiveException>(() =>
            {
                if (writeToFile)
                {
                    reader.WriteEntryToFile(destination);
                    return;
                }
                using var entry = reader.OpenEntryStream();
                entry.CopyTo(Stream.Null);
            });
        }
    }

    [Fact]
    public void GZipArchive_WriteToFile_Skips_Trailer_Validation_When_CheckCrc_Is_False()
    {
        using var stream = new MemoryStream(ReadCorruptedGZipTrailer(corruptCrc: true));
        using var archive = GZipArchive.OpenArchive(
            stream,
            ReaderOptions.ForExternalStream with
            {
                CheckCrc = false,
            }
        );
        var entry = archive.Entries.Single();
        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());

        entry.WriteToFile(destination);

        Assert.Equal(
            new FileInfo(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar")).Length,
            new FileInfo(destination).Length
        );
    }

    [Fact]
    public async Task GZipArchive_WriteToFileAsync_Throws_On_Crc_Mismatch()
    {
        // MemoryStream has nothing to dispose asynchronously
        using var stream = new MemoryStream(ReadCorruptedGZipTrailer(corruptCrc: true));
        await using var archive = await GZipArchive.OpenAsyncArchive(stream);
        var entry = await archive.EntriesAsync.SingleAsync();
        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());

        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await entry.WriteToFileAsync(destination)
        );
    }

    private static byte[] ReadCorruptedGZipTrailer(bool corruptCrc)
    {
        var bytes = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
        var trailer = bytes.AsSpan(bytes.Length - 8);
        var offset = corruptCrc ? 0 : 4;
        var value = BinaryPrimitives.ReadUInt32LittleEndian(trailer[offset..]);
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[offset..], value + 1);
        return bytes;
    }
}
