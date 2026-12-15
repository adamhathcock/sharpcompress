# Allocation roadmap: Deflate setup and ZIP metadata

Release, .NET SDK 10.0.403, .NET 10.0.14, macOS ARM64, BenchmarkDotNet
0.15.8, default tiering. Baseline `506501ca` adds the probes to `d1ae6c1a`.
Run from the repository root:

```sh
dotnet run -c Release --project tests/SharpCompress.Performance -- --scaling --filter '*DeflateSetupBenchmarks*' '*ZipMetadataBenchmarks*'
dotnet run -c Release --project tests/SharpCompress.Performance -- --filter '*DeflateSetupBenchmarks*128*' '*ZipMetadataBenchmarks.Scan*2048*' '*ZipMetadataBenchmarks.WriteAsync*2048*'
dotnet run -c Release --project tests/SharpCompress.Performance -- --filter '*ZipMetadataBenchmarks.FirstOpen*2048*' '*ZipMetadataBenchmarks.WriteAsync*2048*' '*ZipBenchmarks.ZipExtractArchiveApi*'
```

The scaling job covers all sizes with one invocation per iteration. Use the
ordinary job for small timing differences. We ran the scaling matrix in both
orders in separate processes. Ordinary-job means below are candidate then
baseline for compression and scanning (`3c58bd5a`), baseline then candidate
for first-open and writing after the batch adjustment (`44582226`). All byte
units are binary. These are in-memory operations, including disposal.

## 3. Deflate setup

Each operation creates 256 encoders or writes 256 ZIP entries into a preallocated
destination. This table uses 128 zero bytes per entry and default compression.

| Method | Before µs | After µs | Before KiB/op | After KiB/op | After B/entry |
| --- | ---: | ---: | ---: | ---: | ---: |
| Raw Deflate | 1,588 | 1,470 | 1,636 | 326 | 1,304 |
| GZip | 1,588 | 1,504 | 1,666 | 356 | 1,425 |
| ZIP Deflate | 1,667 | 1,544 | 1,761 | 453 | 1,810 |
| ZIP stored | 50.4 | 49.0 | 124.5 | 126.6 | 506 |

ZIP Deflate throughput rose from 154k to 166k entries/s, with Gen0 collections
per 1,000 operations down from 200 to 33. The stored control gained about 8 B
per entry: `Zip64HeaderOffset` now accommodates a 65,535-byte name **plus**
the 30-byte fixed header. Previously the patch could wrap into the filename.

Setup prints sizes and SHA-256 hashes. All 20 outputs matched baseline: raw,
GZip, ZIP Deflate and stored, each at 0, 128 and 1,024 zero bytes and four
64 KiB streams of zeros or seeded random data (`Size=-65536`). For 128 B,
the respective output sizes were 1,536, 6,144, 29,718 and 60,950 bytes.
`DeflateWorkspaceTests` also checks independent .NET decompression, flushes,
mixed inputs, levels, failed finish and double disposal.

- `5ae8d86c`: the hash heads have no reader before `Reset`. Removing the
  first clear left allocations essentially flat. In the single-invocation
  probe the 128 B ZIP case went from 4.30 to 4.06 ms.
- `85fda4a4`: `gen_codes` now uses a local span. Three 56-byte arrays per
  tree-building block disappeared (about 42 KiB for 256 single-block entries).
  Short-run timing varied with tiering; do not add stage timings together.
- `519e6b98`: lease only the three largest arrays. The small distance tree,
  bit-length tree and bit counts stay private. A temporary compact variant
  overlaid the heap and depth spans on a single larger `short[]`. Its pool
  bucket was 8 KiB versus 9 KiB for typed rentals, saving just 16 B per warm
  encoder in the lifetime probe. We kept typed arrays to avoid casts, manual
  offsets and overlapping views. No compressor or stream is shared.

### Retention check

A separate process per implementation opened 1, 4 and 16 independent encoders
at once, keeping each group live until all writes completed. Eighteen rounds
alternated 128 zero bytes with 64 KiB of seeded noise. This is overlapping
lifetimes on one thread, not a parallel throughput test. First and warm
allocations include reflection-based construction. The first group also pays
runtime startup. At 1/4/16 streams the candidate allocated 305,856 / 882,368 /
3,477,504 B for the first round and 1,392 / 5,568 / 22,272 B for the warm
small round. Baseline warm values were 6,800 / 27,200 / 106,112 B.

| 16 streams | Baseline | Typed | Compact prototype |
| --- | ---: | ---: | ---: |
| Largest in-loop managed sample, MiB | 7.54 | 6.46 | 6.42 |
| Post-burst managed heap after GC, MiB | 8.77 | 9.75 | 9.70 |
| Post-GC LOH, bytes | 24 | 24 | 24 |
| Sampled working set / post-GC, MiB | 51.3 / 51.3 | 49.5 / 49.5 | 52.0 / 52.0 |

Sampling is not a peak trace. Post-GC measurements include runtime and pool
bookkeeping initialized during the run; they can exceed earlier samples.
The new typed buckets total 144 KiB of array payload for 16 concurrent leases.
The process-level live-heap increase is a cost to monitor, not a measurement
of those arrays alone.

## 4. ZIP metadata

`Short` and `Long` use 16- and 128-byte ASCII names. `Zip64Comment` uses
128-byte names and comments, with forward-only ZIP64 output for the read
fixture so the central records contain size extras. Read fixtures have one
stored byte per entry. Writer measurements use empty, seekable entries to
exercise patches. At 2,048 entries:

| Path | Shape | Before µs | After µs | Before KiB/op | After KiB/op | After B/entry |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Scan | Short | 323 | 282 | 947 | 867 | 434 |
| Scan | Long | 338 | 334 | 1,619 | 1,316 | 658 |
| Scan | Zip64Comment | 713 | 476 | 2,980 | 1,875 | 938 |
| Async scan | Short | 650 | 561 | 916 | 836 | 418 |
| Async scan | Long | 746 | 599 | 1,588 | 1,285 | 642 |
| Async scan | Zip64Comment | 965 | 772 | 2,949 | 1,844 | 922 |
| Async write | Short | 774 | 619 | 1,489 | 977 | 489 |
| Async write | Long | 858 | 715 | 1,937 | 1,425 | 713 |
| Async write | Zip64Comment | 1,001 | 767 | 2,305 | 1,729 | 865 |

`e0504c33` shares up to 512 bytes of variable-field scratch on modern sync
and async paths, with a format-length fallback. Custom decoders receive
separate owned arrays. `a3d89092` consumes ZIP64 and Unicode path bytes
immediately and stores decoded timestamps. Only AES readers need raw bytes
later. Keeping just that field avoids pinning a whole extra block for a
normally seven-byte value. The low-invocation ZIP64 scan fell from 2,986 to
2,265 KiB with scratch and then to 1,880 KiB with parsed extras.

First-open allocations for short, long and ZIP64 cases were 3.67 → 3.71,
4.52 → 4.22 and 5.40 → 4.48 KiB. At 65,536 entries full extraction fell
from 55,826 → 50,706, 98,833 → 79,378 and 162,839 → 102,930 KiB.
The existing `Zip.deflate.zip` Archive API controls measured 10.73 → 9.71
KiB sync and 12.02 → 11.03 KiB async. These small-file measurements
complement, but do not reproduce, the [200 MiB ZIP profile](../../docs/ZIP_PROFILING.md).

### Async writer staging and output calls

`26fa4138` reuses a 4 KiB local header block and releases oversized scratch.
`3c58bd5a` combines ZIP64 patches and reuses 24 bytes for async patches and
descriptors. `44582226` flushes at 63 KiB in 64 KiB blocks so the last record
usually fits. A separate counting memory destination recorded writes before
and during disposal. All nine archives at 1, 2,048 and 65,536 entries matched
baseline SHA-256 and .NET read the expected entry counts.

| 65,536 entries | Before → after entry writes | Before → after directory writes | Serialized directory and end bytes |
| --- | ---: | ---: | ---: |
| Short | 196,608 → 196,608 | 32 → 63 | 4,063,330 |
| Long | 196,608 → 196,608 | 88 → 177 | 11,403,362 |
| Zip64Comment | 458,752 → 262,144 | 152 → 307 | 19,791,970 |

The directory trades more calls for bounded storage. The initial 32 KiB
prototype needed 1,203 writes for the last case because of tiny trailing
writes. With headroom the largest request was 64,628 bytes. Each tested
shape fit in one 64 KiB staging block at every count. The old stream needed
50, 140 and 242 logical 81,920-byte blocks respectively (6.25, 17.5 and
30.25 MiB of 128 KiB pool buckets, excluding copy scratch). These capacity
figures follow from the serialized lengths and block sizes, not GC totals.
An unusually long record can cross the threshold and use extra blocks; the
bound is one batch plus one record, independent of entry count. The ordered
entry list still grows with the archive. A failed write can leave earlier
batches on the destination; disposal does not retry them.
