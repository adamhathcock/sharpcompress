using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarTruncatedEntryTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Tar_Reader_Throws_When_Entry_Data_Is_Cut_Short(bool gzip, bool useAsync)
    {
        // Header for a 3000 byte entry, then only 1000 bytes of its data.
        var archive = CreateTruncatedArchive();
        if (gzip)
        {
            archive = Compress(archive);
        }
        using var stream = new ForwardOnlyStream(new MemoryStream(archive));

        if (useAsync)
        {
            using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
            await using var reader = await ReaderFactory.OpenAsyncReader(
                asyncStream,
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
                await reader.WriteEntryToAsync(Stream.Null, CancellationToken.None)
            );
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(stream, ReaderOptions.ForExternalStream);
            Assert.True(reader.MoveToNextEntry());
            Assert.Throws<IncompleteArchiveException>(() => reader.WriteEntryTo(Stream.Null));
        }
    }

    [Fact]
    public void Tar_Disposing_Truncated_Entry_After_Read_Failure_Cancels_Reader()
    {
        using var stream = new ForwardOnlyStream(new MemoryStream(CreateTruncatedArchive()));
        using var reader = ReaderFactory.OpenReader(stream, ReaderOptions.ForExternalStream);
        Assert.True(reader.MoveToNextEntry());
        using (var entry = reader.OpenEntryStream())
        {
            Assert.Throws<IncompleteArchiveException>(() => entry.CopyTo(Stream.Null));
        }

        Assert.True(reader.Cancelled);
        Assert.Throws<ReaderCancelledException>(() => reader.MoveToNextEntry());
    }

    [Fact]
    public async Task Tar_Disposing_Truncated_Entry_After_Read_Failure_Cancels_Reader_Async()
    {
        using var stream = new ForwardOnlyStream(new MemoryStream(CreateTruncatedArchive()));
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        var token = TestContext.Current.CancellationToken;
        await using var reader = await ReaderFactory.OpenAsyncReader(
            asyncStream,
            ReaderOptions.ForExternalStream,
            token
        );
        Assert.True(await reader.MoveToNextEntryAsync(token));
        await using (var entry = await reader.OpenEntryStreamAsync(token))
        {
            await Assert.ThrowsAsync<IncompleteArchiveException>(() =>
                entry.CopyToAsync(Stream.Null, 8192, token)
            );
        }

        Assert.True(reader.Cancelled);
        await Assert.ThrowsAsync<ReaderCancelledException>(async () =>
            await reader.MoveToNextEntryAsync(token)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Reader_Throws_When_Skipped_Entry_Is_Cut_Short(bool useAsync)
    {
        var archive = CreateTruncatedArchive();
        using var stream = new ForwardOnlyStream(new MemoryStream(archive));

        if (useAsync)
        {
            using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
            await using var reader = await ReaderFactory.OpenAsyncReader(
                asyncStream,
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
                await reader.MoveToNextEntryAsync(CancellationToken.None)
            );
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(stream, ReaderOptions.ForExternalStream);
            Assert.True(reader.MoveToNextEntry());
            Assert.Throws<IncompleteArchiveException>(() => reader.MoveToNextEntry());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Destination_Error_Survives_Failed_Drain(bool useAsync)
    {
        using var input = new ForwardOnlyStream(new MemoryStream(CreateTruncatedArchive()));
        // A fixed-capacity destination fails on the first write, before the next
        // read exposes the truncated payload during disposal.
        using var output = new MemoryStream(Array.Empty<byte>());
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            using var asyncInput = new AsyncOnlyStream(input, disposeStream: false);
            await using var reader = await ReaderFactory.OpenAsyncReader(
                asyncInput,
                ReaderOptions.ForExternalStream,
                token
            );
            Assert.True(await reader.MoveToNextEntryAsync(token));
            await Assert.ThrowsAsync<NotSupportedException>(async () =>
                await reader.WriteEntryToAsync(output, token)
            );
            Assert.True(reader.Cancelled);
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(input, ReaderOptions.ForExternalStream);
            Assert.True(reader.MoveToNextEntry());
            Assert.Throws<NotSupportedException>(() => reader.WriteEntryTo(output));
            Assert.True(reader.Cancelled);
        }
    }

    [Fact]
    public async Task Tar_PreCancelled_And_Partial_Reads_Preserve_Alignment()
    {
        using var input = new ForwardOnlyStream(new MemoryStream(CreateArchive()));
        using var asyncInput = new AsyncOnlyStream(input, disposeStream: false);
        var token = TestContext.Current.CancellationToken;
        await using var reader = await ReaderFactory.OpenAsyncReader(
            asyncInput,
            ReaderOptions.ForExternalStream,
            token
        );
        Assert.True(await reader.MoveToNextEntryAsync(token));
        await using (var entry = await reader.OpenEntryStreamAsync(token))
        {
            var buffer = new byte[1];
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                entry.ReadAsync(buffer, 0, 1, new CancellationToken(true))
            );
            Assert.Equal(1, await entry.ReadAsync(buffer, 0, 1, token));
        }
        Assert.False(reader.Cancelled);
        Assert.True(await reader.MoveToNextEntryAsync(token));
        Assert.Equal("second.bin", reader.Entry.Key);
        await reader.WriteEntryToAsync(Stream.Null, token);
    }

    [Fact]
    public void Tar_Invalid_Arguments_Leave_Entry_Readable_And_Cancel_Stops_Drain()
    {
        using var input = new MemoryStream(CreateArchive());
        using var reader = ReaderFactory.OpenReader(input, ReaderOptions.ForExternalStream);
        Assert.True(reader.MoveToNextEntry());
        var entry = reader.OpenEntryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => entry.Read(new byte[1], 1, 1));
        Assert.Equal(0, entry.ReadByte());
        var position = input.Position;
        reader.Cancel();
        entry.Dispose();
        Assert.Equal(position, input.Position);
    }

    [Theory]
    [InlineData(511)]
    [InlineData(512)]
    [InlineData(513)]
    public async Task Tar_Partial_Close_Advances_To_The_Next_Entry(int size)
    {
        var token = TestContext.Current.CancellationToken;
        var data = CreateArchive(size);

        using var archive = TarArchive.OpenArchive(new MemoryStream(data));
        var names = new List<string>();
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.OpenEntryStream();
            Assert.Equal(0, stream.ReadByte());
            names.Add(entry.Key!);
        }
        Assert.Equal(["first.bin", "second.bin"], names);

        await using var asyncArchive = await TarArchive.OpenAsyncArchive(
            new MemoryStream(data),
            cancellationToken: token
        );
        names.Clear();
        await foreach (var entry in asyncArchive.EntriesAsync)
        {
            var stream = await entry.OpenEntryStreamAsync(token);
            await using var scope = stream.DisposeAsyncScope();
            Assert.Equal(1, await stream.ReadAsync(new byte[1], 0, 1, token));
            names.Add(entry.Key!);
        }
        Assert.Equal(["first.bin", "second.bin"], names);

        using var reader = ReaderFactory.OpenReader(new MemoryStream(data));
        Assert.True(reader.MoveToNextEntry());
        using (var stream = reader.OpenEntryStream())
        {
            Assert.Equal(0, stream.ReadByte());
        }
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("second.bin", reader.Entry.Key);

        await using var asyncReader = await ReaderFactory.OpenAsyncReader(
            new MemoryStream(data),
            cancellationToken: token
        );
        Assert.True(await asyncReader.MoveToNextEntryAsync(token));
        await using (var stream = await asyncReader.OpenEntryStreamAsync(token))
        {
            Assert.Equal(1, await stream.ReadAsync(new byte[1], 0, 1, token));
        }
        Assert.True(await asyncReader.MoveToNextEntryAsync(token));
        Assert.Equal("second.bin", asyncReader.Entry.Key);
    }

    [Theory]
    [InlineData(511)]
    [InlineData(512)]
    [InlineData(513)]
    public async Task Tar_Cut_Payload_Is_Reported(int size)
    {
        var token = TestContext.Current.CancellationToken;
        var data = CreateArchive(size).AsSpan(0, 512 + size - 1).ToArray();

        await AssertArchiveListingFails(data, token);

        using var reader = ReaderFactory.OpenReader(new MemoryStream(data));
        Assert.True(reader.MoveToNextEntry());
        var partial = reader.OpenEntryStream();
        Assert.Equal(0, partial.ReadByte());
        Assert.Throws<IncompleteArchiveException>(() => partial.Dispose());

        await using var asyncReader = await ReaderFactory.OpenAsyncReader(
            new MemoryStream(data),
            cancellationToken: token
        );
        Assert.True(await asyncReader.MoveToNextEntryAsync(token));
        var asyncPartial = await asyncReader.OpenEntryStreamAsync(token);
        Assert.Equal(1, await asyncPartial.ReadAsync(new byte[1], 0, 1, token));
        await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
            await asyncPartial.DisposeAsync()
        );
    }

    [Theory]
    [InlineData(511)]
    [InlineData(513)]
    public async Task Tar_Reader_Keeps_The_Entry_Data_When_Padding_Is_Cut(int size)
    {
        var token = TestContext.Current.CancellationToken;
        var data = CreateArchive(size).AsSpan(0, 512 + size).ToArray();

        await AssertArchiveListingFails(data, token);

        using var reader = ReaderFactory.OpenReader(new MemoryStream(data));
        Assert.True(reader.MoveToNextEntry());
        using (var output = new MemoryStream())
        {
            reader.WriteEntryTo(output);
            Assert.Equal(size, output.Length);
        }
        Assert.False(reader.MoveToNextEntry());

        await using var asyncReader = await ReaderFactory.OpenAsyncReader(
            new MemoryStream(data),
            cancellationToken: token
        );
        Assert.True(await asyncReader.MoveToNextEntryAsync(token));
        using (var output = new MemoryStream())
        {
            await asyncReader.WriteEntryToAsync(output, token);
            Assert.Equal(size, output.Length);
        }
        Assert.False(await asyncReader.MoveToNextEntryAsync(token));
    }

    // The archive checks the padded end of each entry before it returns the entry.
    private static async Task AssertArchiveListingFails(byte[] data, CancellationToken token)
    {
        using var archive = TarArchive.OpenArchive(new MemoryStream(data));
        await using var asyncArchive = await TarArchive.OpenAsyncArchive(
            new MemoryStream(data),
            cancellationToken: token
        );
        for (var i = 0; i < 2; i++)
        {
            Assert.Throws<IncompleteArchiveException>(() => archive.Entries.ToList());
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
                await asyncArchive.EntriesAsync.ToListAsync()
            );
        }
    }

    private static byte[] CreateArchive(int firstSize = 3000)
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, new TarWriterOptions(CompressionType.None, true)))
        {
            writer.Write("first.bin", new MemoryStream(new byte[firstSize]), null);
            writer.Write("second.bin", new MemoryStream(new byte[10]), null);
        }
        return output.ToArray();
    }

    private static byte[] CreateTruncatedArchive()
    {
        var truncated = new byte[512 + 1000];
        Array.Copy(CreateArchive(), truncated, truncated.Length);
        return truncated;
    }

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress))
        {
            gzip.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }
}
