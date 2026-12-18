# Allocation roadmap: steps 0–2

BenchmarkDotNet 0.15.8, macOS ARM64, SDK 10.0.403, .NET 10.0.14, Release,
default tiering. The baseline is `62d41f5a` (probes on `9d2d3c0c`); the
candidate is `9fb91fda`. The subsequent faulted-loader retry change
`0a099ed0` affects opened archives, not the new-archive add workload.
These are local measurements, separate from the exploratory roadmap numbers.

```sh
dotnet run -c Release --project tests/SharpCompress.Performance -- --scaling --filter '*WritableAddBenchmarks*' '*StoredWriterBenchmarks*'
dotnet run -c Release --project tests/SharpCompress.Performance -- --filter '*SourceByteBenchmarks*' '*ZipCodecBenchmarks*reduce1*' '*ZipCodecBenchmarks*implode*' '*ZipCodecBenchmarks*deflate*'
dotnet run -c Release --project tests/SharpCompress.Performance -- --scaling --filter '*ZipCodecBenchmarks*ppmd*'
```

Each command starts a fresh process; the runner uses the in-process toolchain.
`--scaling` must be first. It selects one invocation, three warmups and seven
measurements instead of 30 invocations, five warmups and 30 measurements.
The low-invocation job is useful for scaling and large allocation differences;
its short timings and small allocation differences are noisy. We ran that job
baseline then candidate and repeated in reverse order. Tables below use the
candidate-then-baseline comparison, reporting means and binary units.

## Writable archives

Prebuilt names, `Stream.Null`, creation through disposal, including the final
entry count. No serialization. The async case accesses the sync collection
after the pause to include deferred materialization on an archive with no source.
The separate stored writer control includes ZIP finalization and has no key index.

| Sync ZIP, `/` unless noted | Before µs | After µs | Before KiB | After KiB |
| --- | ---: | ---: | ---: | ---: |
| 1 | 2.88 | 2.72 | 2.04 | 1.88 |
| 16 | 21.98 | 7.42 | 21.38 | 7.18 |
| 2,048 | 45,972 | 425 | 1,847 | 570 |
| 2,048, backslash | 120,671 | 450 | 231,111 | 682 |
| 2,048, paused, backslash | 101,132 | 540 | 230,485 | 682 |

With indexing alone (`16639dc4`), the 2,048 backslash case took 12.85 ms
unpaused versus 0.16 ms paused. Appending to a current list (`2fb0e444`)
removed the remaining rebuilds. Across ZIP/TAR, sync/async, both separators
and both pause settings, 512 → 2,048 grew **2.56–4.39× in mean time and
3.98–4.05× in allocation**. The matrix also includes 1, 16 and 128.
The paused ZIP backslash case fell 99.7% to about 341 B/entry, with Gen0
collections per 1,000 operations falling from 28,000 to zero in this sample.

The index lives with the edited archive. To estimate retained storage, inspect
`keyCounts.EnsureCapacity(0)` and measure allocation of a fresh, equally sized
`Dictionary<string,int>` with `StringComparer.OrdinalIgnoreCase` (no growth).
At 1, 512 and 2,048 entries the capacities were 3, 919 and 4,049, costing
216, 25,864 and 113,504 bytes respectively. Unchanged keys share their
strings. Backslashes add 56 bytes per normalized name here (112 KiB at 2,048).
These are storage estimates, not process or peak heap measurements.

## Byte reads and ZIP decoding

`677165d0` removed the 2,097,152 bytes per 65,536 warmed `ReadByte` calls.
Mean time went from 382 to 275 µs; the reused-array control took 265 and
259 µs. The allocation test measures just the warmed loop.

Each extraction starts with fixture bytes in memory, opens a new archive and
copies 100,926 decoded bytes to `Stream.Null`, including disposal. The backing
read counts come from a separate sync setup pass. These async memory operations
do not represent suspended file I/O.

| Codec | Before µs | After µs | Before KiB | After KiB |
| --- | ---: | ---: | ---: | ---: |
| Reduce1 | 947 | 436 | 2,181 | 267 |
| Reduce1 async | 3,691 | 1,448 | 2,439 | 281 |
| Implode | 399 | 355 | 889 | 178 |
| Implode async | 1,513 | 1,406 | 1,147 | 179 |
| Deflate | 440 | 440 | 10.82 | 10.86 |
| Deflate async | 530 | 509 | 11.78 | 11.85 |
| Deflate64 | 682 | 637 | 85.06 | 85.09 |
| Deflate64 async | 254 | 259 | 86.04 | 86.08 |
| PPMd (low invocation) | 37,610 | 38,381 | 51,295 | 49,441 |
| PPMd async (low invocation) | 40,765 | 40,918 | 52,062 | 49,443 |

Reduce1 reached 221 MiB/s sync and 66 MiB/s async, down 88% in allocation
in both cases (approximately 2.7 and 2.8 MiB allocated per decoded MiB).
Gen0/1/2 counts per 1,000 operations went from 233/33/33 sync and
267/133/133 async to 33/33/33 each. PPMd still allocates its I1 dictionaries.

After decoder scratch and direct memory output (`03ff215a`), the low-invocation
Reduce1 runs already used 270/271 KiB sync/async, but still made 61,325
one-byte requests. Rebuilding with different bounds on the Reduce input
array gave the following ordinary-job results:

| Refill KiB | Total backing reads | Sync µs | Async µs | Sync KiB | Async KiB |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 96 | 504 | 1,408 | 267 | 281 |
| 4 | 51 | 600 | 1,387 | 273 | 277 |
| 16 | 40 | 593 | 1,387 | 297 | 299 |

All three eliminated one-byte requests, fetching the same 67,054 bytes
including headers as the 61,360-read baseline. Choose 1 KiB (`9fb91fda`)
for the smallest decoder footprint. Only bounded substreams with a known
compressed size batch reads. No new pool or post-disposal cache is involved.
