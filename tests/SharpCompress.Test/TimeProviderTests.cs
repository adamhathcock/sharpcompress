using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;
using SharpCompress.Services;
using Xunit;

namespace SharpCompress.Test;

public class TimeProviderTests
{
    [Fact]
    public void Nested_Overrides_Restore_The_Previous_Clock_After_An_Exception()
    {
        Assert.Same(TimeProvider.System, LibraryDefaults.Time);
        var outer = new FakeTimeProvider(TestTime.Instant);
        using (LibraryDefaults.UseTimeProvider(outer))
        {
            Assert.Throws<InvalidOperationException>(FailInNestedScope);
            Assert.Same(outer, LibraryDefaults.Time);
        }
        Assert.Same(TimeProvider.System, LibraryDefaults.Time);

        static void FailInNestedScope()
        {
            using var scope = TestTime.Freeze(330);
            Assert.Equal(TimeSpan.FromMinutes(330), LibraryDefaults.Time.GetLocalNow().Offset);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task Overlapping_Async_Flows_Have_Independent_Clocks()
    {
        var ready = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var first = ReadOffsetAsync(-480);
        var second = ReadOffsetAsync(480);
        Assert.Same(TimeProvider.System, LibraryDefaults.Time);
        ready.SetResult(true);
        Assert.Equal(TimeSpan.FromHours(-8), await first);
        Assert.Equal(TimeSpan.FromHours(8), await second);

        async Task<TimeSpan> ReadOffsetAsync(int minutes)
        {
            using var scope = TestTime.Freeze(minutes);
            await ready.Task;
            return LibraryDefaults.Time.GetLocalNow().Offset;
        }
    }
}
