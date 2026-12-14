using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipDosTimeRangeTests
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 480)]
    [InlineData(true, -480)]
    [InlineData(true, 330)]
    public async Task ZipWriter_Uses_Local_Time_For_Both_Headers(bool useAsync, int offsetMinutes)
    {
        using var scope = TestTime.Freeze(offsetMinutes);
        using var output = new MemoryStream();
        using var source = new MemoryStream([1]);
        var wallTime = new DateTime(2024, 2, 29, 23, 59, 58, DateTimeKind.Unspecified);
        var options = new ZipWriterOptions(CompressionType.None) { LeaveStreamOpen = true };
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var writer = new ZipWriter(output, options);
            await writer.WriteDirectoryAsync("dir", null, token);
            await writer.WriteAsync("dir/default", source, modificationTime: null, token);
            await writer.WriteAsync("dir/explicit", Stream.Null, TestTime.Utc.AddHours(1), token);
            await writer.WriteAsync("dir/unspecified", Stream.Null, wallTime, token);
        }
        else
        {
            using var writer = new ZipWriter(output, options);
            writer.WriteDirectory("dir", null);
            writer.Write("dir/default", source, modificationTime: null);
            writer.Write("dir/explicit", Stream.Null, TestTime.Utc.AddHours(1));
            writer.Write("dir/unspecified", Stream.Null, wallTime);
        }

        var local = TestTime.LocalAt(offsetMinutes);
        DateTime?[] expected = [local, local, local.AddHours(1), wallTime];
        output.Position = 0;
        using (var archive = ZipArchive.OpenArchive(output, ReaderOptions.ForExternalStream))
        {
            Assert.Equal(expected, archive.Entries.Select(entry => entry.LastModifiedTime));
        }
        output.Position = 0;
        using var reader = ReaderFactory.OpenReader(output);
        foreach (var time in expected)
        {
            Assert.True(reader.MoveToNextEntry());
            Assert.Equal(time, reader.Entry.LastModifiedTime);
            Assert.Equal(DateTimeKind.Local, reader.Entry.LastModifiedTime?.Kind);
        }
    }

    public static TheoryData<DateTime, DateTime> OutOfRangeTimes =>
        new()
        {
            { new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Local), new DateTime(1980, 1, 1) },
            {
                new DateTime(1979, 12, 31, 23, 59, 58, DateTimeKind.Local),
                new DateTime(1980, 1, 1)
            },
            { DateTime.MinValue, new DateTime(1980, 1, 1) },
            {
                new DateTime(2108, 1, 1, 0, 0, 0, DateTimeKind.Local),
                new DateTime(2107, 12, 31, 23, 59, 58)
            },
        };

    [Theory]
    [MemberData(nameof(OutOfRangeTimes))]
    public void ZipWriter_Clamps_Times_Outside_The_Dos_Range(DateTime written, DateTime expected)
    {
        using var memoryStream = new MemoryStream();
        using (var writer = new ZipWriter(memoryStream, new ZipWriterOptions(CompressionType.None)))
        {
            writer.Write("a.txt", new MemoryStream(new byte[] { 1, 2, 3 }), written);
        }

        memoryStream.Position = 0;
        using var archive = ZipArchive.OpenArchive(memoryStream);
        Assert.Equal(expected, archive.Entries.Single().LastModifiedTime);
    }
}
