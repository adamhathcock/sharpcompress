using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Filters;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;

namespace SharpCompress.Performance;

public class Program
{
    public static async Task Main(string[] args)
    {
        if (args is ["--generate-images", var directory])
        {
            await ImageFixtures.GenerateAsync(directory, System.Threading.CancellationToken.None);
            return;
        }

        if (args.Length == 1 && args[0] == "--ppmd-lifetime")
        {
            Benchmarks.PpmdI1Lifetime.Run();
            return;
        }

        // Check if profiling mode is requested
        if (args.Length > 0 && args[0].Equals("--profile", StringComparison.OrdinalIgnoreCase))
        {
            await RunWithProfiler(args);
            return;
        }

        Type[] imageBenchmarks =
        [
            typeof(Benchmarks.ImageArchiveReadBenchmarks),
            typeof(Benchmarks.ImageArchiveWriteBenchmarks),
        ];
        if (args is ["--images" or "--measure-images", ..])
        {
            if (!Directory.Exists(Environment.GetEnvironmentVariable("SHARPCOMPRESS_IMAGES")))
            {
                throw new DirectoryNotFoundException(
                    "Set SHARPCOMPRESS_IMAGES to the generated fixtures directory."
                );
            }
            if (args[0] == "--measure-images")
            {
                ImageMeasurements.Run(args[1..]);
                return;
            }

            // A single PPMd invocation can exceed a minute on these JPEGs.
            var imageJob = Job
                .Default.WithToolchain(
                    new InProcessEmitToolchain(TimeSpan.FromHours(2), logOutput: true)
                )
                .WithWarmupCount(1)
                .WithIterationCount(3)
                .WithInvocationCount(1)
                .WithUnrollFactor(1);
            BenchmarkSwitcher
                .FromTypes(imageBenchmarks)
                .Run(args[1..], DefaultConfig.Instance.AddJob(imageJob));
            return;
        }

        // Keep the quadratic baseline affordable without changing ordinary jobs.
        var scaling = args.Length > 0 && args[0] == "--scaling";
        var config = DefaultConfig.Instance.AddJob(
            Job.Default.WithToolchain(InProcessEmitToolchain.Instance)
                .WithWarmupCount(scaling ? 3 : 5)
                .WithIterationCount(scaling ? 7 : 30)
                .WithInvocationCount(scaling ? 1 : 30)
                .WithUnrollFactor(scaling ? 1 : 2)
        );

        BenchmarkSwitcher
            .FromAssembly(typeof(Program).Assembly)
            .Run(
                scaling ? args[1..] : args,
                config.AddFilter(
                    new SimpleFilter(b => Array.IndexOf(imageBenchmarks, b.Descriptor.Type) < 0)
                )
            );
    }

    private static async Task RunWithProfiler(string[] args)
    {
        var profileType = "cpu";
        var outputPath = "./profiler-snapshots";
        var workload = "rar";
        string? inputPath = null;
        int? iterations = null;
        var useAsync = false;

        try
        {
            for (var i = 1; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "--type" when i + 1 < args.Length:
                        profileType = args[++i].ToLowerInvariant();
                        break;
                    case "--output" when i + 1 < args.Length:
                        outputPath = args[++i];
                        break;
                    case "--workload" when i + 1 < args.Length:
                        workload = args[++i].ToLowerInvariant();
                        break;
                    case "--input" when i + 1 < args.Length:
                        inputPath = args[++i];
                        break;
                    case "--iterations" when i + 1 < args.Length:
                        if (!int.TryParse(args[++i], out var count) || count <= 0)
                        {
                            throw new ArgumentException("--iterations must be a positive integer.");
                        }
                        iterations = count;
                        break;
                    case "--async":
                        useAsync = true;
                        break;
                    default:
                        throw new ArgumentException($"Unknown or incomplete option: {args[i]}");
                }
            }

            switch (workload)
            {
                case "rar" when inputPath is null && !useAsync:
                    var benchmark = new Benchmarks.RarBenchmarks();
                    benchmark.Setup();
                    await MeasureProfile(
                        profileType,
                        outputPath,
                        workload,
                        iterations ?? 100,
                        benchmark.RarExtractArchiveApiAsync
                    );
                    break;

                case "bzip2-compress":
                case "bzip2-decompress":
                    if (inputPath is null)
                    {
                        throw new ArgumentException("--input is required for BZip2 workloads.");
                    }
                    var input = File.ReadAllBytes(inputPath);
                    var mode =
                        workload == "bzip2-compress"
                            ? CompressionMode.Compress
                            : CompressionMode.Decompress;
                    await MeasureProfile(profileType, outputPath, workload, iterations ?? 10, () =>
                        RunBZip2(input, mode, useAsync)
                    );
                    break;

                default:
                    throw new ArgumentException(
                        $"Unknown workload or unsupported options: {workload}"
                    );
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error running profiler: {ex.Message}");
            Environment.ExitCode = 1;
        }
    }

    private static async Task MeasureProfile(
        string profileType,
        string outputPath,
        string workload,
        int iterations,
        Func<Task> runIteration
    )
    {
        if (profileType is not ("cpu" or "memory" or "none"))
        {
            throw new ArgumentException("--type must be cpu, memory, or none.");
        }

        Console.WriteLine($"{workload}: {iterations} iterations ({profileType} mode)");
        await runIteration();
        var watch = new Stopwatch();
        long allocatedBytes;
        using (
            var profiler = profileType switch
            {
                "cpu" => Test.JetbrainsProfiler.Cpu(outputPath),
                "memory" => Test.JetbrainsProfiler.Memory(outputPath),
                _ => null,
            }
        )
        {
            watch.Start();
            // Include allocations from continuations that run on other threads.
            var before = GC.GetTotalAllocatedBytes(precise: true);
            for (var i = 0; i < iterations; i++)
            {
                await runIteration();
            }
            allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - before;
            watch.Stop();
        }

        Console.WriteLine(
            $"{(double)allocatedBytes / iterations:N0} allocated B/op; {watch.Elapsed.TotalMilliseconds / iterations:N2} ms/op"
        );
        if (profileType == "cpu")
        {
            Console.WriteLine($"Profiler snapshot saved to: {outputPath}");
        }
    }

    private static async Task RunBZip2(byte[] input, CompressionMode mode, bool useAsync)
    {
        if (useAsync)
        {
            if (mode == CompressionMode.Compress)
            {
                await using var encoder = await BZip2Stream.CreateAsync(
                    Stream.Null,
                    mode,
                    decompressConcatenated: false,
                    leaveOpen: true
                );
                await encoder.WriteAsync(input.AsMemory());
            }
            else
            {
                using var source = new MemoryStream(input, writable: false);
                await using var decoder = await BZip2Stream.CreateAsync(
                    source,
                    mode,
                    decompressConcatenated: true
                );
                await decoder.CopyToAsync(Stream.Null);
            }
        }
        else if (mode == CompressionMode.Compress)
        {
            using var encoder = BZip2Stream.Create(
                Stream.Null,
                mode,
                decompressConcatenated: false,
                leaveOpen: true
            );
            encoder.Write(input, 0, input.Length);
        }
        else
        {
            using var source = new MemoryStream(input, writable: false);
            using var decoder = BZip2Stream.Create(source, mode, decompressConcatenated: true);
            decoder.CopyTo(Stream.Null);
        }
    }
}
