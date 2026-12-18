using System;
using Microsoft.Extensions.Time.Testing;
using SharpCompress.Services;

namespace SharpCompress.Test;

internal static class TestTime
{
    internal const uint UnixSeconds = 1_700_000_000;
    internal static readonly DateTimeOffset Instant = DateTimeOffset.FromUnixTimeSeconds(
        UnixSeconds
    );

    // Stable entry metadata for tests that don't need to advance the clock.
    internal static DateTime Utc => Instant.UtcDateTime;
    internal static DateTime Local => LibraryDefaults.Time.ToLocalTime(Utc);

    // Compute expected wall times from the fixture's offset, independently of the active clock.
    internal static DateTime LocalAt(int offsetMinutes, long unixSeconds = UnixSeconds) =>
        DateTime.SpecifyKind(
            DateTimeOffset
                .FromUnixTimeSeconds(unixSeconds)
                .ToOffset(TimeSpan.FromMinutes(offsetMinutes))
                .DateTime,
            DateTimeKind.Local
        );

    internal static IDisposable Freeze(int offsetMinutes = 0)
    {
        var clock = new FakeTimeProvider(Instant);
        var zone =
            offsetMinutes == 0
                ? TimeZoneInfo.Utc
                : TimeZoneInfo.CreateCustomTimeZone(
                    "TestZone",
                    TimeSpan.FromMinutes(offsetMinutes),
                    "TestZone",
                    "TestZone"
                );
        clock.SetLocalTimeZone(zone);
        return LibraryDefaults.UseTimeProvider(clock);
    }
}
