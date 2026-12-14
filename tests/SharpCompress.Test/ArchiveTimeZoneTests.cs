using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Time.Testing;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Services;
using SharpCompress.Writers;
using Xunit;

namespace SharpCompress.Test;

public class ArchiveTimeZoneTests
{
    [Theory]
    [InlineData(ArchiveType.Tar, CompressionType.None)]
    [InlineData(ArchiveType.SevenZip, CompressionType.LZMA)]
    public void Local_Timestamps_Cross_Daylight_Saving_And_Zone_Boundaries(
        ArchiveType format,
        CompressionType compression
    )
    {
#if WINDOWS
        const string pacific = "Pacific Standard Time";
#else
        const string pacific = "America/Los_Angeles";
#endif
        var clock = new FakeTimeProvider(TestTime.Instant);
        clock.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById(pacific));
        using var output = new MemoryStream();
        var options = new WriterOptions(compression) { LeaveStreamOpen = true };
        using (LibraryDefaults.UseTimeProvider(clock))
        using (var writer = WriterFactory.OpenWriter(output, format, options))
        {
            // Two seconds apart in UTC, across the spring-forward gap in California.
            using var first = new MemoryStream([1]);
            using var second = new MemoryStream([2]);
            writer.Write("before", first, new DateTime(2024, 3, 10, 1, 59, 58, DateTimeKind.Local));
            writer.Write("after", second, new DateTime(2024, 3, 10, 3, 0, 0, DateTimeKind.Local));
        }

        using var scope = TestTime.Freeze(330);
        output.Position = 0;
        using var archive = ArchiveFactory.OpenArchive(output);
        var times = archive.Entries.ToDictionary(
            entry => entry.Key!,
            entry => entry.LastModifiedTime
        );
        Assert.Equal(new DateTime(2024, 3, 10, 15, 29, 58), times["before"]);
        Assert.Equal(new DateTime(2024, 3, 10, 15, 30, 0), times["after"]);
        Assert.All(times.Values, time => Assert.Equal(DateTimeKind.Local, time?.Kind));
    }
}
