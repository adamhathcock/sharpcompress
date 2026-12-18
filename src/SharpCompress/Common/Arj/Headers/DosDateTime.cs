using System;
using SharpCompress.Services;

namespace SharpCompress.Common.Arj.Headers;

public class DosDateTime
{
    public DateTime DateTime { get; }

    internal DateTime? EntryTime => DateTime == DateTime.MinValue ? null : DateTime;

    public DosDateTime(long dosValue)
        : this(dosValue, HostOS.MsDos) { }

    internal DosDateTime(long rawValue, HostOS host)
    {
        // ARJ's ts_native stores an unsigned Unix time only for Unix and NeXT hosts.
        var value = unchecked((uint)rawValue);
        DateTime = host is HostOS.Unix or HostOS.NeXT
            ? LibraryDefaults.Time.ToLocalTime(Utility.UnixTimeToDateTime(value))
            : Utility.DosDateToDateTime(value, useFallback: false);
    }

    public override string ToString() =>
        DateTime.ToString("yyyy-MM-dd HH:mm:ss", Constants.DefaultCultureInfo);
}
