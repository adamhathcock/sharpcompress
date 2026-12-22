using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO;
using System.Linq;
using SharpCompress.Performance.Benchmarks;

namespace SharpCompress.Performance;

// Run the same synchronous operations as BenchmarkDotNet, with explicit trace
// boundaries and no instrumentation inside the entry or compression loops.
internal static class ImageMeasurements
{
    public static void Run(string[] cases)
    {
        var archives = ImageArchiveReadBenchmarks.Archives();
        static string Method(string path) =>
            Path.GetFileNameWithoutExtension(path)["local-".Length..];
        var available = archives
            .SelectMany(path => new[] { $"Archive.{Method(path)}", $"Reader.{Method(path)}" })
            .Concat(ImageArchiveWriteBenchmarks.Methods.Select(method => $"Write.{method}"))
            .ToArray();
        var selected = new HashSet<string>(
            cases.Length == 0 ? available : cases,
            StringComparer.OrdinalIgnoreCase
        );
        if (selected.Except(available, StringComparer.OrdinalIgnoreCase).Any())
        {
            throw new ArgumentException(
                $"Available cases: {string.Join(", ", available)}",
                nameof(cases)
            );
        }

        using var events = new MeasurementEvents();
        using var process = Process.GetCurrentProcess();
        Console.WriteLine(
            "case,phase,operations,elapsed_ms_per_op,cpu_ms_per_op,allocated_bytes_per_op,gen0,gen1,gen2"
        );
        foreach (var path in archives)
        {
            var archive = $"Archive.{Method(path)}";
            var reader = $"Reader.{Method(path)}";
            if (!selected.Contains(archive) && !selected.Contains(reader))
            {
                continue;
            }
            var benchmark = new ImageArchiveReadBenchmarks { Name = path };
            benchmark.SetupRead();
            if (selected.Contains(archive))
            {
                Measure(archive, benchmark.ReadArchive);
            }
            if (selected.Contains(reader))
            {
                Measure(reader, benchmark.ReadReader);
            }
        }

        ImageArchiveWriteBenchmarks? writer = null;
        foreach (var method in ImageArchiveWriteBenchmarks.Methods)
        {
            var name = $"Write.{method}";
            if (selected.Contains(name))
            {
                if (writer is null)
                {
                    writer = new ImageArchiveWriteBenchmarks();
                    writer.SetupWrite();
                }
                Measure(name, () => writer.Write(method));
            }
        }

        void Measure(string name, Action operation)
        {
            var elapsed = Batch("first", 1);
            // Keep short operations visible in a sampled trace. Slow codecs
            // already produce enough samples with a single full archive.
            Batch("repeat", (int)Math.Clamp(1000 / elapsed, 1, 500));

            double Batch(string phase, int count)
            {
                events.Begin(name, phase);
                var cpu = process.TotalProcessorTime;
                var gen0 = GC.CollectionCount(0);
                var gen1 = GC.CollectionCount(1);
                var gen2 = GC.CollectionCount(2);
                var allocated = GC.GetTotalAllocatedBytes(precise: true);
                var start = Stopwatch.GetTimestamp();
                for (var i = 0; i < count; i++)
                {
                    operation();
                }
                var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
                var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                var collections0 = GC.CollectionCount(0) - gen0;
                var collections1 = GC.CollectionCount(1) - gen1;
                var collections2 = GC.CollectionCount(2) - gen2;
                events.End(name, phase);
                Console.WriteLine(
                    FormattableString.Invariant(
                        $"{name},{phase},{count},{ms / count:F3},{cpuMs / count:F3},{allocated / count},{collections0},{collections1},{collections2}"
                    )
                );
                return ms;
            }
        }
    }

    [EventSource(Name = "SharpCompress-ImageMeasurements")]
    private sealed class MeasurementEvents : EventSource
    {
        [Event(1)]
        public void Begin(string name, string phase) => WriteEvent(1, name, phase);

        [Event(2)]
        public void End(string name, string phase) => WriteEvent(2, name, phase);
    }
}
