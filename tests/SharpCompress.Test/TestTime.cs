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
