# SharpCompress Performance Benchmarks

This project contains performance benchmarks for SharpCompress using [BenchmarkDotNet](https://benchmarkdotnet.org/).

See the [roadmap](../../docs/roadmap.md) for open work. Follow the
[performance workflow and decision rules](../../.agents/skills/sharpcompress-performance/SKILL.md)
when evaluating a change. The workflow is also available to agents as
`sharpcompress-performance`.

## Measurement reports

- [Archive comparisons](archive-performance-results.md) and [allocation studies](allocation-guidelines.md#completed-studies)
- [Decoder scratch, buffering and async I/O](decoder-results.md)
- [Choosing `IndexOf`, `IndexOfAny` or a scalar scan](span-searches.md)
- [Partial entry reads](partial-read-results.md) and [entry failure audit](entry-failure-audit.md)
- [JPEG baseline](image-measurements.md) and [optimization results](image-optimization-results.md)

## Overview

The benchmarks test all major archive formats supported by SharpCompress:
- **Zip**: Read (Archive & Reader API) and Write operations, each with sync and async variants
- **Tar**: Read (Archive & Reader API) and Write operations, including Tar.GZip, each with sync and async variants
- **Rar**: Read operations (Archive & Reader API), each with sync and async variants
- **7Zip**: Read operations and encrypted/unencrypted writing for LZMA and LZMA2, each with sync and async variants
- **GZip**: Compression and decompression, each with sync and async variants
- **XZ / BCJ**: XZ decompression and isolated x86, ARM, ARM-Thumb, PowerPC, SPARC, and IA-64 filters, using sync and both async read overloads
- **File-backed async I/O**: ZIP extraction with Deflate, Deflate64, BZip2, and LZMA; 7z extraction with LZMA and LZMA2; Tar.XZ and Tar.ZStandard streaming extraction; ZIP writing with BZip2 and ZStandard

For the controlled XZ pooling evaluation, workload details, and remaining hotspots,
see [XZ profiling](../../docs/XZ_PROFILING.md). `XzBcjBenchmarks` uses built-in synthetic
inputs by default; set `SHARPCOMPRESS_XZ_PROFILE_FILE` to profile a local `.xz` file
for its XZ cases. Filter cases remain independent of that file.

`SevenZipEncryptionBenchmarks` covers a 256 KiB file and 100 small files, with
unencrypted data, encrypted data, and encrypted data plus headers. See
[7z allocation profiling](../../docs/SEVENZIP_ALLOCATION_PROFILING.md) for the
controlled before/after results and measurement boundaries.

## Running Benchmarks

### Large JPEG archives

Generate the fixtures once from the repository root. Use an empty directory
and allow about 2 GB for the inputs and round-trip outputs. The generator
uses `cjpeg` and `djpeg` from libjpeg-turbo. For all external fixtures install
`7zz` (tested with 26.01), `7z` with Zstandard encoding (p7zip 17.05), and
`rar`. Missing archive tools are reported and their fixtures skipped. The
local tools cannot create Shrink, Reduce or Implode ZIPs.

```bash
export SHARPCOMPRESS_IMAGES="$PWD/artifacts/jpeg"
dotnet run -c Release --project tests/SharpCompress.Performance -- --generate-images "$SHARPCOMPRESS_IMAGES"
dotnet test tests/SharpCompress.Test -c Release -f net10.0 --filter FullyQualifiedName~ImageArchiveTests
7zz t "$SHARPCOMPRESS_IMAGES/sharp-*.cbz"
```

Reuse the same directory across revisions. The tests check all 22 seeded
JPEGs (about 115 MB total) by name, order, size, compression method and SHA-256.
BenchmarkDotNet loads the external archives or JPEGs into memory in global
setup. Each measurement reads a whole archive to `Stream.Null` or writes all
22 pages into a reusable buffer. Generation, disk I/O and integrity checks
are outside the measurements.

```bash
dotnet run -c Release --project tests/SharpCompress.Performance -- --images --filter '*'
```

Use `'*None*'` for a quick stored-only run. The opt-in `--images` job runs
one warmup and three measured iterations, with one invocation per iteration.
Allow several minutes per PPMd case.

#### Measure allocations and trace CPU

See the [JPEG measurements](image-measurements.md) for the baseline and
method-level profiles, and the [optimization results](image-optimization-results.md)
for before/after comparisons. For a quick comparison, use the same fixtures and
benchmark methods directly:

```bash
dotnet build -c Release tests/SharpCompress.Performance
perf=tests/SharpCompress.Performance/bin/Release/net10.0/SharpCompress.Performance.dll
dotnet "$perf" --measure-images Archive.Deflate Reader.Deflate Write.Deflate
dotnet "$perf" --measure-images > artifacts/image-measurements.csv
```

Omit case names to measure every available archive and all six writers.
Each case reports the first operation, then a batch of 1–500 operations
targeting one second. A case can reuse pools warmed by earlier cases.
Elapsed time, process CPU and managed bytes allocated are per archive;
Gen 0/1/2 collection counts are totals for the batch. The process counters
include other runtime threads. Use `--images` for repeated benchmark runs.

For CPU and allocation attribution install `dotnet-trace` and trace a
separate run. Use a single case for an unambiguous top-method report:

```bash
dotnet-trace collect --profile dotnet-sampled-thread-time,gc-verbose \
  --providers SharpCompress-ImageMeasurements -o artifacts/write.nettrace \
  -- dotnet "$perf" --measure-images Write.LZMA
dotnet-trace report artifacts/write.nettrace topN
```

The `SharpCompress-ImageMeasurements` provider emits `Begin` and `End` events
with case and phase names. In an EventPipe viewer, restrict stacks to those
intervals to exclude fixture setup. `topN` covers the entire process.
Sampled thread time can include waits. Use untraced CSV runs for timings.

### Run all benchmarks
```bash
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release
```

### Run specific benchmark class
```bash
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --filter "*ZipBenchmarks*"
```

Use `--filter "*AsyncFileBenchmarks*"` to measure real `FileStream` I/O separately
from the memory-backed archive benchmarks. The write cases use temporary files
deleted on close. See [the comparison with master](performance-vs-master.md)
for the selected workloads and results.

### Run with specific job configuration
```bash
# Quick run for testing (1 warmup, 1 iteration)
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --job Dry

# Short run (3 warmup, 3 iterations)
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --job Short

# Medium run (default)
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --job Medium
```

### Export results
```bash
# Export to JSON
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --exporters json

# Export to multiple formats
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --exporters json markdown html
```

### List available benchmarks
```bash
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --list flat
```

## Baseline Results

The baseline results are stored in `baseline-results.md` and represent the expected performance characteristics of the library. These results are used in CI to detect significant performance regressions.

### Generate Baseline (Automated)

Use the build target to generate baseline results:
```bash
dotnet run --project build/build.csproj -- generate-baseline
```

This will:
1. Build the performance project
2. Run all benchmarks
3. Combine the markdown reports into `baseline-results.md`
4. Clean up temporary artifacts

### Generate Baseline (Manual)

To manually update the baseline:
1. Run the benchmarks: `dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --exporters markdown --artifacts baseline-output`
2. Combine the results: `cat baseline-output/results/*-report-github.md > baseline-results.md`
3. Review the changes and commit if appropriate

## JetBrains Profiler Integration

The performance project supports JetBrains profiler for detailed CPU and memory profiling during local development.

### Prerequisites

Install JetBrains profiler tools from: https://www.jetbrains.com/profiler/

### Run with CPU Profiling
```bash
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --profile --type cpu --output ./my-cpu-snapshots
```

### Run with Memory Profiling
```bash
dotnet run --project tests/SharpCompress.Performance/SharpCompress.Performance.csproj --configuration Release -- --profile --type memory --output ./my-memory-snapshots
```

To profile BZip2 directly, select compression or decompression and supply a raw
input file or a `.bz2` member, respectively:

```bash
dotnet run --project tests/SharpCompress.Performance -c Release -- \
  --profile --type memory --workload bzip2-compress \
  --input tests/TestArchives/Archives/Tar.tar --output ./my-memory-snapshots
```

The app loads the input and runs one warm-up before taking the `Before` snapshot.
Each measured iteration opens a new codec and discards its output. The command
prints process-wide allocated bytes per operation; use `--type none` to take
those measurements without profiler overhead.

The self-attached profiler saves heap snapshots and collects sampled allocation
data where supported. To collect **full** allocation data between `Before` and
`After`, build in Release and launch the compiled benchmark app under the
dotMemory command-line profiler:

```bash
dotMemory start --use-api --save-to-file=./bzip2-allocations.dmw \
  ./tests/SharpCompress.Performance/bin/Release/net10.0/SharpCompress.Performance -- \
  --profile --type memory --workload bzip2-compress --input tests/TestArchives/Archives/Tar.tar
```

In this mode, dotMemory controls the workspace path via `--save-to-file`.

### Profiler Options
- `--profile`: Enable profiler mode
- `--type cpu|memory|none`: Choose profiling type (default: cpu)
- `--output <path>`: Set the self-profiler snapshot directory (default: ./profiler-snapshots)
- `--workload rar|bzip2-compress|bzip2-decompress`: Choose the workload (default: rar)
- `--input <path>`: Supply the input for a BZip2 workload
- `--async`: Use the async BZip2 API (memory-backed I/O)
- `--iterations <count>`: Set the number of measured operations (default: 100 for RAR, 10 for BZip2)

## CI Integration

The performance benchmarks run automatically in GitHub Actions on:
- Push to `master` or `release` branches
- Pull requests to `master` or `release` branches
- Manual workflow dispatch

Results are displayed in the GitHub Actions summary and uploaded as artifacts.

## Benchmark Configuration

The benchmarks are configured with minimal iterations for CI efficiency:
- **Warmup Count**: 1 iteration
- **Iteration Count**: 3 iterations
- **Invocation Count**: 1
- **Unroll Factor**: 1
- **Toolchain**: InProcessEmitToolchain (for fast execution)

These settings provide a good balance between speed and accuracy for CI purposes. For more accurate results, use the `Short`, `Medium`, or `Long` job configurations.

## Memory Diagnostics

All benchmarks include memory diagnostics using `[MemoryDiagnoser]`, which provides:
- Total allocated memory per operation
- Gen 0/1/2 collection counts

## Understanding Results

Key metrics in the benchmark results:
- **Mean**: Average execution time
- **Error**: Half of 99.9% confidence interval
- **StdDev**: Standard deviation
- **Allocated**: Total managed memory allocated per operation

## Contributing

When adding new benchmarks:
1. Create a new class in the `Benchmarks/` directory
2. Inherit from `ArchiveBenchmarkBase` for archive-related benchmarks
3. Add `[MemoryDiagnoser]` attribute to the class
4. Use `[Benchmark(Description = "...")]` for each benchmark method
5. Add `[GlobalSetup]` for one-time initialization
6. Update this README if needed
