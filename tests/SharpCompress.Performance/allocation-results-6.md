# Allocation roadmap: PPMd I1 workspace lifetime

Release, .NET 10.0.14, macOS ARM64, Apple M4, BenchmarkDotNet 0.15.8,
default tiering. `03ce8400` adds the baseline, `fd74fe5a` reuses model
scratch, `fc3386eb` adds the lifetime probe and `166fc3c7` changes dictionary
ownership. Run from the repository root:

```sh
dotnet run -c Release --project tests/SharpCompress.Performance -- --scaling --filter '*PpmdI1*' '*ZipCodec*ppmd*'
dotnet run -c Release --project tests/SharpCompress.Performance -- --filter '*ZipCodec*ExtractAsync*ppmd*'
dotnet run -c Release --project tests/SharpCompress.Performance -- --ppmd-lifetime
```

## Model and settings

Separate `dotnet-trace` runs with `gc-verbose,dotnet-sampled-thread-time`
attributed sampled `PpmState[]` allocations mainly to `CreateSuccessors`
and occasionally to `ReduceOrder`. The two methods can nest. Each now
owns a separate 16-slot stack per model. Together they cost 576 bytes on
this runtime including array headers and field references. Only the pushed
prefix is read. The arrays share the lifetime of the model's dictionary.

The scaling job ran baseline, scratch, final and then in reverse, each in
a new process. Representative allocations per operation:

| Case | Baseline | Scratch | Final |
|---|---:|---:|---:|
| Serialize settings, 1 MiB | 1 MiB | 1 MiB | 72 B |
| Serialize settings, 16 MiB | 16 MiB | 16 MiB | 72 B |
| Encode 32 KiB, 16 MiB | 16.05 MiB | 16.04 MiB | 16.04 MiB |
| Decode 32 KiB, 16 MiB | 16.05 MiB | 16.04 MiB | 16.04 MiB |
| `Zip.ppmd.zip`, sync | 48.28 MiB | 48.12 MiB | 48.12 MiB |
| `Zip.ppmd.zip`, async | 48.28 MiB | 48.13 MiB | 48.12 MiB |

The raw probe uses order 6, seed 42 and 32 possible byte values. All 36
setup round trips matched, including identical compressed SHA-256
`045E59E40A01E9098E2137435946A044A74E5C385C651B356AAEF5432E8DFEC9`.
The 16 MiB raw decode means were 15.40/15.82 ms before and 16.33/15.39 ms
after. Sync ZIP extraction (100,926 bytes) took 39.08/39.71 ms before and
40.68/40.53 ms after. Each scaling ZIP operation triggered one collection
in each generation. The large savings apply to settings and retained memory,
not bytes allocated when every entry is decoded.

The short async job was noisy, so we repeated async ZIP extraction with
the ordinary job (30 invocations per iteration). The first pair measured
40.51 → 44.07 ms, with the candidate overlapping other validation. Reversing
the order gave 40.74 ms final versus 40.07 ms baseline (2.36 versus 2.40
MiB/s). Gen2 collections per operation **increased** from 0.97 to 1.37–1.50
despite the smaller live heap. No throughput improvement is claimed.

## Lifetime measurements

The same `--ppmd-lifetime` executable ran against each Release library in
a fresh process. Inputs are 32 KiB of seeded random data. The mixed case
alternates 1 and 16 MiB; others use 16 MiB. Each stream receives new settings.
The probe checks every decoded byte, holds **all disposed stream wrappers**
until the last measurement and forces full collections with each batch open
and after disposal. Parallel cases open all models before decoding in parallel.
These are sampled live peaks, not continuous process high-water marks.

MiB, baseline → final. Allocation uses process-wide counters. Live heap
columns are deltas from pre-open, with negative noise clamped to zero.

| Case | Allocated | Peak live | Retained live |
|---|---:|---:|---:|
| Single | 16.10 → 16.03 | 16.08 → 16.07 | 16.08 → <0.01 |
| Sequential ×8 | 128.82 → 128.28 | 128.61 → 16.12 | 128.61 → <0.01 |
| Mixed ×8 | 68.82 → 68.28 | 68.60 → 16.20 | 68.61 → 0.07 |
| Parallel ×4 | 64.54 → 64.31 | 64.49 → 64.41 | 64.50 → 0.27 |
| Parallel ×16 | 257.86 → 256.74 | 257.50 → 257.53 | 257.50 → 0.39 |

Absolute process MiB (peak / post-disposal), including unrelated runtime
state. LOH size includes fragmentation. Working set depends on which pages
the OS has made resident; dropping references need not reduce it immediately.

| Case | LOH before | LOH final | Working set before | Working set final |
|---|---:|---:|---:|---:|
| Single | 16 / 16 | 16 / <0.01 | 49 / 49 | 48 / 47 |
| Sequential ×8 | 128 / 128 | 32 / <0.01 | 53 / 44 | 64 / 47 |
| Mixed ×8 | 68 / 68 | 17 / <0.01 | 44 / 44 | 49 / 47 |
| Parallel ×4 | 64 / 64 | 64 / <0.01 | 44 / 44 | 52 / 49 |
| Parallel ×16 | 256 / 256 | 256 / <0.01 | 54 / 54 | 62 / 50 |

Scratch alone left all eight sequential dictionaries live (128 MiB LOH).
Releasing the model on disposal and removing decoder storage from settings
eliminated that retention. Concurrent active decoders still require one
dictionary each. Direct callers reusing one settings object across successive
decoder opens now allocate a fresh dictionary each time. ZIP readers already
create new settings per entry. Sequential ZIP encoders still reuse storage.

## Reader arena experiment

`StartModel` is not a release boundary: contexts, state arrays and allocator
nodes contain references to the backing array. The isolated prototype used
the baseline's reusable settings in a sequential loop, discarded each stream
and model before reuse, and cleared the entire backing array before starting
a new model. A separate weak-reference check confirmed the old model was
collectible before reuse. The test sequence was 1, 1, 16, 16, 1, 32, 32,
16, 16 MiB; only consecutive exact matches up to 16 MiB reused storage.
Concurrent streams used independent settings. No global cache was added.

For 32 KiB of decoded data, after warmup, 32 operations per batch in fresh,
cleared, cleared, fresh order, the 16 MiB case fell from 16,821,991 to
42,169 B/op but took 5.87–5.89 ms cleared versus 5.82–5.86 ms fresh.
In a separate eight-entry burst, sampled working set rose from 63 to 76 MiB
with clearing. At 1 MiB the timings were essentially tied (5.75 ms cleared
versus 5.74–5.79 ms fresh). This is a codec-level prototype, excluding
reader plumbing and lease coordination. Keep fresh dictionaries: the full
clear touches pages a short decode never needs, and a retained arena would
extend that cost across entries.
