using System;
using JetBrains.Profiler.Api;
using JetBrains.Profiler.SelfApi;

namespace SharpCompress.Test;

public static class JetbrainsProfiler
{
    private sealed class CpuClass : IDisposable
    {
        public CpuClass(string snapshotPath)
        {
            DotTrace.Init();
            var config2 = new DotTrace.Config();
            config2.SaveToDir(snapshotPath);
            DotTrace.Attach(config2);
            DotTrace.StartCollectingData();
        }

        public void Dispose()
        {
            DotTrace.StopCollectingData();
            DotTrace.SaveData();
            DotTrace.Detach();
        }
    }

    private sealed class MemoryClass : IDisposable
    {
        private readonly bool _startedUnderProfiler;

        public MemoryClass(string snapshotPath)
        {
            var features = MemoryProfiler.GetFeatures();
            _startedUnderProfiler = (features & MemoryFeatures.Ready) != 0;
            if (_startedUnderProfiler)
            {
                if ((features & MemoryFeatures.CollectAllocations) == 0)
                {
                    throw new InvalidOperationException("Start dotMemory with --use-api.");
                }

                MemoryProfiler.GetSnapshot("Before");
                MemoryProfiler.CollectAllocations(true);
                return;
            }

            DotMemory.Init();
            var config = new DotMemory.Config();
            config.UseLogLevelVerbose();
            config.SaveToDir(snapshotPath);
            DotMemory.Attach(config);
            try
            {
                DotMemory.GetSnapshot("Before");
            }
            catch
            {
                DotMemory.Detach();
                throw;
            }
        }

        public void Dispose()
        {
            if (_startedUnderProfiler)
            {
                try
                {
                    MemoryProfiler.GetSnapshot("After");
                }
                finally
                {
                    MemoryProfiler.CollectAllocations(false);
                }

                return;
            }

            try
            {
                DotMemory.GetSnapshot("After");
            }
            finally
            {
                Console.WriteLine($"dotMemory workspace: {DotMemory.Detach()}");
            }
        }
    }

    public static IDisposable Cpu(string snapshotPath) => new CpuClass(snapshotPath);

    public static IDisposable Memory(string snapshotPath) => new MemoryClass(snapshotPath);
}
