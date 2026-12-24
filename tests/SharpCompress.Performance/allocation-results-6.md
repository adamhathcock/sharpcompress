# Step 6: PPMd I1 workspace lifetime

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
reader plumbing and lease coordination. This experiment kept fresh
dictionaries because a full clear touches pages a short decode never needs.
The later [ZIP cache study](image-optimization-results.md#step-4-results)
adopted bounded reuse for eligible entries. Keep short decodes as a control
when measuring the cost of clearing and retention.

## Follow-up: why ZIP allocated 48 MiB before cache reuse

The fixture has three nonempty entries, each declaring a 16 MiB model,
but only 100,926 decoded bytes in total. The 48 MiB is cumulative allocation,
not simultaneous live memory. Reducing the declared dictionary to the file
size is not equivalent: the allocator uses the dictionary boundaries to
decide when to restore the model, which can change the decoded bytes.

We tried backing the logical address space with lazily allocated 64 KiB
pages. A growable prefix alone is insufficient: text starts at the bottom,
contexts grow down from the top, and state storage starts between them.
The page table preserved all three positions and the exact final bound.
Six-byte states, their four-byte successor fields and allocator copies can
cross page boundaries. The prototype handled split reads and writes and
used model-local scratch for split state scans.

The first version reduced `Zip.ppmd.zip` extraction to **1.93 MiB** but
raised sync time to 55 ms. Looking up pages once per contiguous state scan
instead of once per byte recovered much of that loss. Inlining hints and
a shared read-only zero page did not resolve the cost on other inputs.
Allocation alone is misleading here: a dictionary that fills still needs
all its pages, plus the page table, and pays for indirect access throughout.

For future experiments, keep both the ZIP fixture and a dictionary-pressure
control. The raw control used `new Random(42).NextBytes(data)` followed by
`data[i] &= mask`, a fresh encoder and decoder per operation, a reused
`MemoryStream` destination, `ReadExactly` and an EOF check. Compare the
compressed SHA-256 to the flat implementation as well as round-tripping.
For example, the 256 KiB, mask 255, order 6, 1 MiB case produces 268,387
bytes with SHA-256
`E7B8A42651A2BD3CF9C856EEF9A26D39085C90412649FA654569098DCF1AD0FE`.

**Decision: reject paging.** The final prototype had no inlining hints or
shared zero page. Fresh processes ran flat (`675cec2b`), paged, paged, flat.
With `--scaling --filter '*ZipCodec*ppmd*'` the flat sync/async jobs
allocated 48.11/48.12 MiB versus 1.92/1.93 MiB paged. Sync means ranged
from 39.35–39.68 ms flat versus 38.65–43.95 ms paged; async means were
51.14–55.44 ms versus 53.53–55.03 ms. No reliable ZIP speedup.

Raw controls, ms per operation. Ranges span the best time from each of
the two processes, not BenchmarkDotNet means (60 repetitions for 32 KiB,
four for larger inputs). All five compressed hashes matched the baseline.

| Input / mask / order / dictionary | Flat encode | Paged encode | Flat decode | Paged decode |
|---|---:|---:|---:|---:|
| 32 KiB / 31 / 6 / 16 MiB | 5.00–5.05 | 6.82–6.90 | 5.91–5.94 | 7.47 |
| 256 KiB / 255 / 6 / 1 MiB | 149 | 152–161 | 192–200 | 194–198 |
| 256 KiB / 31 / 6 / 1 MiB | 40.7–40.9 | 58.1–58.4 | 47.9 | 62.3–62.8 |
| 256 KiB / 15 / 12 / 2 MiB | 34.0–34.1 | 51.6–52.9 | 37.2–37.4 | 54.2–55.0 |
| 1 MiB / 7 / 6 / 16 MiB | 112–114 | 177–180 | 117–120 | 181–183 |

The most useful control was the compressible 1 MiB input: profiling only
the small ZIP or uniformly random data would have missed the regression.
Future work should keep flat addressing in the symbol loop and measure
workspace acquisition and release separately.
