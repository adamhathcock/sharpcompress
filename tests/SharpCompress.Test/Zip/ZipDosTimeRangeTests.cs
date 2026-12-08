using System;
using System.IO;
using System.Linq;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipDosTimeRangeTests
{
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
