using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Threading;
using Xunit;

namespace SharpCompress.Test.Mocks;

/// <summary>
/// Records what the current async flow rents from <see cref="ArrayPool{T}.Shared"/>, using the
/// events that .NET publishes for its array pools. Tests that use it belong in
/// <see cref="SharedArrayPoolCollection"/>.
/// </summary>
internal sealed class SharedArrayPoolRecorder : EventListener
{
    private const int BufferRented = 1;
    private const int BufferReturned = 3;

    private static readonly AsyncLocal<SharedArrayPoolRecorder?> Current = new();

    private readonly object _lock = new();
    private readonly Dictionary<(int Pool, int Buffer), int> _active = new();
    private readonly HashSet<(int Pool, int Buffer)> _returned = new();
    private readonly Dictionary<int, int> _rentCounts = new();
    private int _doubleReturns;

    public SharedArrayPoolRecorder() => Current.Value = this;

    public int RentCount
    {
        get
        {
            lock (_lock)
            {
                return _rentCounts.Values.Sum();
            }
        }
    }

    public int RentCountOf<T>()
    {
        lock (_lock)
        {
            return _rentCounts.TryGetValue(PoolId<T>(), out var count) ? count : 0;
        }
    }

    /// <summary>Lengths of the arrays that are rented and not yet returned.</summary>
    public int[] ActiveLengths<T>()
    {
        lock (_lock)
        {
            return _active.Where(x => x.Key.Pool == PoolId<T>()).Select(x => x.Value).ToArray();
        }
    }

    public void AssertAllReturned()
    {
        lock (_lock)
        {
            Assert.NotEmpty(_rentCounts);
            Assert.Empty(_active.Values);
            Assert.Equal(0, _doubleReturns);
        }
    }

    public override void Dispose()
    {
        Current.Value = null;
        base.Dispose();
    }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name == "System.Buffers.ArrayPoolEventSource")
        {
            EnableEvents(eventSource, EventLevel.Verbose);
        }
    }

    // Must not rent from a shared pool, for example by formatting a string: that would recurse.
    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (Current.Value != this || eventData.EventId is not (BufferRented or BufferReturned))
        {
            return;
        }
        var payload = eventData.Payload!;
        var pool = (int)payload[2]!;
        var key = (pool, (int)payload[0]!);
        lock (_lock)
        {
            if (eventData.EventId == BufferRented)
            {
                _active[key] = (int)payload[1]!;
                _returned.Remove(key);
                _rentCounts[pool] = _rentCounts.TryGetValue(pool, out var count) ? count + 1 : 1;
            }
            else if (_active.Remove(key))
            {
                _returned.Add(key);
            }
            else if (_returned.Contains(key))
            {
                _doubleReturns++;
            }
        }
    }

    private static int PoolId<T>() => ArrayPool<T>.Shared.GetHashCode();
}

// Pool events add allocations to every rental in the process, which would disturb
// allocation tests that run at the same time.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SharedArrayPoolCollection
{
    public const string Name = "Shared array pool";
}
