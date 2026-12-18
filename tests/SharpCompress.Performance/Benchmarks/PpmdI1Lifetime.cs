using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using SharpCompress.Compressors.PPMd;

namespace SharpCompress.Performance.Benchmarks;

// Keep forced collections out of the BenchmarkDotNet timing job.
internal static class PpmdI1Lifetime
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[] Encode(byte[] data)
    {
        using var source = new MemoryStream();
        using (var encoder = PpmdStream.Create(new PpmdProperties(1 << 20, 6), source, true))
        {
            encoder.Write(data, 0, data.Length);
        }
        return source.ToArray();
    }

    public static void Run()
    {
        // This input fits the smallest dictionary without a restart.
        var data = new byte[32768];
        new Random(42).NextBytes(data);
        var compressed = Encode(data);
        Console.WriteLine("case,allocated,peakLive,retainedLive,peakLOH,retainedLOH,peakWS,postWS");
        Measure("warmup", compressed, data, 8, 1, true);
        Measure("single", compressed, data, 1, 1, false);
        Measure("repeated", compressed, data, 8, 1, false);
        Measure("mixed", compressed, data, 8, 1, true);
        Measure("parallel4", compressed, data, 4, 4, false);
        Measure("parallel16", compressed, data, 16, 16, false);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Measure(
        string name,
        byte[] compressed,
        byte[] data,
        int count,
        int width,
        bool mixed
    )
    {
        var buffers = Enumerable.Range(0, width).Select(_ => new byte[data.Length]).ToArray();
        var streams = new PpmdStream[count];
        var before = GC.GetTotalMemory(true);
        var allocated = GC.GetTotalAllocatedBytes(true);
        long peak = 0,
            peakLoh = 0,
            peakWs = 0;
        for (var start = 0; start < count; start += width)
        {
            var size = mixed && start % 2 == 0 ? 1 : 16;
            try
            {
                for (var i = 0; i < width; i++)
                {
                    streams[start + i] = PpmdStream.Create(
                        new PpmdProperties(size << 20, 6),
                        new MemoryStream(compressed),
                        false
                    );
                }
                void Decode(int i)
                {
                    streams[start + i].ReadExactly(buffers[i]);
                    if (!buffers[i].AsSpan().SequenceEqual(data))
                    {
                        throw new InvalidDataException();
                    }
                }
                if (width == 1)
                {
                    Decode(0);
                }
                else
                {
                    Parallel.For(0, width, Decode);
                }
                peak = Math.Max(peak, GC.GetTotalMemory(true) - before);
                peakLoh = Math.Max(peakLoh, GC.GetGCMemoryInfo().GenerationInfo[3].SizeAfterBytes);
                peakWs = Math.Max(peakWs, Environment.WorkingSet);
            }
            finally
            {
                for (var i = 0; i < width; i++)
                {
                    streams[start + i]?.Dispose();
                }
            }
        }
        allocated = GC.GetTotalAllocatedBytes(true) - allocated;
        var retained = Math.Max(0, GC.GetTotalMemory(true) - before);
        var loh = GC.GetGCMemoryInfo().GenerationInfo[3].SizeAfterBytes;
        Console.WriteLine(
            $"{name},{allocated},{peak},{retained},{peakLoh},{loh},{peakWs},{Environment.WorkingSet}"
        );
        // Isolate what a caller retaining disposed wrappers keeps alive.
        GC.KeepAlive(streams);
        GC.KeepAlive(buffers);
    }
}
