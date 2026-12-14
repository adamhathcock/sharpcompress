using System;

namespace SharpCompress.Services;

internal static class TimeProviderExtensions
{
    internal static DateTime GetLocalDateTime(this TimeProvider provider)
    {
        var now = provider.GetLocalNow();
        // DateTimeOffset.LocalDateTime always uses the host zone, even for a simulated clock.
        return provider == TimeProvider.System
            ? now.LocalDateTime
            : DateTime.SpecifyKind(now.DateTime, DateTimeKind.Local);
    }

    internal static DateTime? ToLocalTime(this TimeProvider provider, DateTime? value) =>
        value is { } time ? provider.ToLocalTime(time) : null;

    internal static DateTime ToLocalTime(this TimeProvider provider, DateTime value)
    {
        // Archive writers interpret an unspecified value as local wall time.
        if (value.Kind == DateTimeKind.Unspecified)
        {
            return DateTime.SpecifyKind(value, DateTimeKind.Local);
        }

        // Native conversions preserve the hidden DST flag on ambiguous local DateTimes.
        if (provider == TimeProvider.System || value.Kind == DateTimeKind.Local)
        {
            return value.ToLocalTime();
        }

        var local = TimeZoneInfo.ConvertTimeFromUtc(value, provider.LocalTimeZone);
        return DateTime.SpecifyKind(local, DateTimeKind.Local);
    }

    internal static DateTime ToUniversalTime(this TimeProvider provider, DateTime value)
    {
        if (provider == TimeProvider.System || value.Kind == DateTimeKind.Utc)
        {
            return value.ToUniversalTime();
        }

        // ConvertTimeToUtc requires an untagged wall time when the zone differs from the host.
        var local = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(local, provider.LocalTimeZone);
    }
}
