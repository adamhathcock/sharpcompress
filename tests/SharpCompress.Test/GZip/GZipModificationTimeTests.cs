using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives.GZip;
using SharpCompress.Readers.GZip;
using SharpCompress.Writers.GZip;
using Xunit;
using SharpCompressionMode = SharpCompress.Compressors.CompressionMode;
using SystemCompressionMode = System.IO.Compression.CompressionMode;

namespace SharpCompress.Test.GZip;

public class GZipModificationTimeTests
{
    private static readonly DateTime UnixEpoch = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GZip_Zero_Mtime_Is_Missing(bool useAsync)
    {
        var bytes = CreateGZip(0);
        Assert.Null(await ReadStreamMtime(bytes, useAsync));
        Assert.Null(await ReadReaderMtime(bytes, useAsync));
        Assert.Null(await ReadArchiveMtime(bytes, useAsync));
    }

    [Theory]
    [InlineData(0x7FFFFFFFu, false)]
    [InlineData(0x7FFFFFFFu, true)]
    [InlineData(0x80000000u, false)]
    [InlineData(0x80000000u, true)]
    [InlineData(0xFFFFFFFFu, false)]
    [InlineData(0xFFFFFFFFu, true)]
    public async Task GZip_Read_Mtime_Is_Unsigned(uint mtime, bool useAsync)
    {
        using var scope = TestTime.Freeze(330);
        var expected = TestTime.LocalAt(330, mtime);
        var bytes = CreateGZip(mtime);

        DateTime?[] times =
        [
            await ReadStreamMtime(bytes, useAsync),
            await ReadReaderMtime(bytes, useAsync),
            await ReadArchiveMtime(bytes, useAsync),
        ];
        Assert.All(times, time =>
        {
            Assert.Equal(expected, time);
            Assert.Equal(DateTimeKind.Local, time?.Kind);
        });
    }

    [Theory]
    [InlineData(2147483648L, -1, 2147483647u)] // One tick before the signed 32-bit cutoff
    [InlineData(2208988800L, 0, 2208988800u)] // 2040-01-01
    [InlineData(4294967295L, 0, 4294967295u)] // 2106-02-07 06:28:15
    [InlineData(4294967296L, -1, 4294967295u)] // One tick before the unsigned 32-bit cutoff
    [InlineData(4294967296L, 0, 0u)] // Out of range: no time stamp
    [InlineData(-315619200L, 0, 0u)] // 1960-01-01, out of range: no time stamp
    public void GZipStream_Write_Mtime_Is_Unsigned(long seconds, int tickOffset, uint expected)
    {
        using var output = new MemoryStream();
        using (
            var gzip = new SharpCompress.Compressors.Deflate.GZipStream(
                output,
                SharpCompressionMode.Compress
            )
        )
        {
            gzip.LastModified = UnixEpoch.AddSeconds(seconds).AddTicks(tickOffset);
            gzip.Write([1, 2, 3], 0, 3);
        }

        Assert.Equal(expected, BinaryPrimitives.ReadUInt32LittleEndian(output.ToArray().AsSpan(4)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(480)]
    [InlineData(-480)]
    [InlineData(330)]
    public void GZipStream_Write_Mtime_Uses_Utc_Seconds(int offsetMinutes)
    {
        using var scope = TestTime.Freeze(offsetMinutes);
        var utc = TestTime.Utc;
        var local = TestTime.LocalAt(offsetMinutes);

        Assert.Equal(TestTime.UnixSeconds, WriteStreamMtime(null));
        Assert.Equal(TestTime.UnixSeconds, WriteStreamMtime(local));
        Assert.Equal(TestTime.UnixSeconds, WriteStreamMtime(utc));
        Assert.Equal(
            TestTime.UnixSeconds,
            WriteStreamMtime(DateTime.SpecifyKind(local, DateTimeKind.Unspecified))
        );
    }

    [Fact]
    public void GZipWriter_Write_Local_Mtime_Is_Stored_As_Utc()
    {
        var local = TestTime.Local;
        using var output = new MemoryStream();
        using (
            var writer = new GZipWriter(output, new GZipWriterOptions { LeaveStreamOpen = true })
        )
        {
            writer.Write("file.txt", new MemoryStream([1, 2, 3]), local);
        }

        Assert.Equal(
            TestTime.UnixSeconds,
            BinaryPrimitives.ReadUInt32LittleEndian(output.ToArray().AsSpan(4))
        );
    }

    private static uint WriteStreamMtime(DateTime? lastModified)
    {
        using var output = new MemoryStream();
        using (
            var gzip = new SharpCompress.Compressors.Deflate.GZipStream(
                output,
                SharpCompressionMode.Compress
            )
        )
        {
            gzip.LastModified = lastModified;
            gzip.Write([1, 2, 3], 0, 3);
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(output.ToArray().AsSpan(4));
    }

    private static byte[] CreateGZip(uint mtime)
    {
        using var output = new MemoryStream();
        using (
            var gzip = new System.IO.Compression.GZipStream(output, SystemCompressionMode.Compress)
        )
        {
            gzip.Write([1, 2, 3], 0, 3);
        }
        var bytes = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), mtime);
        return bytes;
    }

    private static async Task<DateTime?> ReadStreamMtime(byte[] bytes, bool useAsync)
    {
        using var gzip = new SharpCompress.Compressors.Deflate.GZipStream(
            new MemoryStream(bytes),
            SharpCompressionMode.Decompress
        );
        var buffer = new byte[16];
        if (useAsync)
        {
            await gzip.ReadAsync(buffer, 0, buffer.Length);
        }
        else
        {
            _ = gzip.Read(buffer, 0, buffer.Length);
        }
        return gzip.LastModified;
    }

    private static async Task<DateTime?> ReadReaderMtime(byte[] bytes, bool useAsync)
    {
        if (useAsync)
        {
            await using var reader = await GZipReader.OpenAsyncReader(new MemoryStream(bytes));
            Assert.True(await reader.MoveToNextEntryAsync());
            return reader.Entry.LastModifiedTime;
        }
        using var syncReader = GZipReader.OpenReader(new MemoryStream(bytes));
        Assert.True(syncReader.MoveToNextEntry());
        return syncReader.Entry.LastModifiedTime;
    }

    private static async Task<DateTime?> ReadArchiveMtime(byte[] bytes, bool useAsync)
    {
        if (useAsync)
        {
            await using var archive = await GZipArchive.OpenAsyncArchive(new MemoryStream(bytes));
            return (await archive.EntriesAsync.FirstAsync()).LastModifiedTime;
        }
        using var syncArchive = GZipArchive.OpenArchive(new MemoryStream(bytes));
        return syncArchive.Entries.Single().LastModifiedTime;
    }
}
