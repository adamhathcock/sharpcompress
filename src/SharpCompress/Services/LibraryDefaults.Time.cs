using System;
using System.Threading;

namespace SharpCompress.Services;

internal static partial class LibraryDefaults
{
    // Keep clock overrides local to the current async flow, including parallel tests.
    private static readonly AsyncLocal<TimeProvider?> timeOverride = new();

    internal static TimeProvider Time => timeOverride.Value ?? TimeProvider.System;

    internal static IDisposable UseTimeProvider(TimeProvider provider)
    {
        var scope = new TimeScope(timeOverride.Value);
        timeOverride.Value = provider;
        return scope;
    }

    private sealed class TimeScope(TimeProvider? previous) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (!disposed)
            {
                timeOverride.Value = previous;
                disposed = true;
            }
        }
    }
}
