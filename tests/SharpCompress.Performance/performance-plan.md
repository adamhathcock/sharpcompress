# Archive performance: branch review and plan

Reviewed `adam/archive-performance` at `0dbde84b`. The [28-case comparison](performance-vs-master.md)
measured `45266c2e` against `841fa198`, before the later codec and 7z changes
and the merge from master. It is useful evidence for that revision, not a
scorecard for HEAD. The current merge base with `origin/master` is `bbe9e6a4`.

## Implemented correction

**A failed 7z hint now costs one probe (`b8479ac`).** In
[`ArchiveDetector.Async.cs`](../../src/SharpCompress/Services/ArchiveDetector.Async.cs),
both factory lookup and format detection skip the exact instance that just
rejected the stream. The remaining factories retain their order.
`ServiceWorkflowTests` covers correct and incorrect hints, sync and async
fallback, and restoration of a nonzero starting position after a miss.

**BZip2 full-block allocation regression corrected (`e0fe4ee0`).** Growing a
`char[]` saved memory on small entries but allocated and copied intermediate
arrays on large blocks. A 1,950,000-byte deterministic random payload compressed
with BZip2 level 9 took **5.51 MB → 7.59 MB → 4.95 MB** per warm sync decode
(merge base → original attempt → correction). The decoder now keeps byte
symbols and grows fourfold up to the declared limit. The first decode also
improved (5.64 MB → 7.73 MB → 5.09 MB); all decoded SHA-256 hashes matched.
On the small three-entry ZIP, warm sync allocations fell from 3.07 MB to
2.83 MB versus the original attempt. See the [file-backed async results](performance-vs-master.md#current-branch-validation).

## Validated existing changes — retain

| Attempt | Result versus `bbe9e6a4` |
| --- | --- |
| Deflate64 pooled history window | File-backed ZIP: 895 → 97 kB/op, 12% faster in both run orders. Sync memory-backed ZIP: first extraction 1,089 → 494 kB; next ten averaged 878 → 87 kB. Output hashes matched. Keep the initialized-history guarantees. |
| Bounded 7z LZMA read-ahead and fast decode | Solid LZMA extraction took 39–43% less time from file and 80–81% less from memory. LZMA2 saved bytes in both; its file timing changed direction. No further buffering change justified. |
| 7z metadata and folder reuse | 64-entry non-solid file, warm: scan 134 → 59 kB/op, full extraction 234 → 94 kB/op. The solid control also improved (69 → 38 and 86 → 45 kB/op). All 64 entries were counted and extracted payloads verified. |
| Shared copy and per-entry async paths | 1 MiB copy saved 81,944 B/op on both immediate and suspended I/O. Extracting 64 small ZIP entries via Archive with suspending streams fell from 1,580 → 287 kB/op; memory control 137 → 64 kB/op. TAR and 7z extraction also saved bytes. Output hashes matched. |
| 7z async writer and encoder scratch | Writing 64 small LZMA2 files with suspending I/O fell from 3.67 → 1.33 MB/op; memory control 3.50 → 1.24 MB/op. Archive hashes matched in both modes. No throughput claim from these allocation probes. |

The supplemental probes above used Release/net10.0 and identical inputs on
both revisions. Many-entry file probes used 10 warmups and 50 iterations;
suspending-stream probes used 20 measured iterations on a single-thread
continuation pump. These are whole-branch comparisons, not savings attributable
to any one pooling annotation. kB and MB here are decimal managed bytes.

## Future work — no implementation decision yet

1. **Secondary allocation targets.** Profile Deflate64 dynamic Huffman
   tables only after measuring the pooled window. For sync ZIP, use a
   many-entry fixture to separate directory scan cost from payload decoding
   before proposing another header optimization.

## BZip2 writer allocation follow-up

[Full dotMemory captures](README.md#run-with-memory-profiling), using
dotMemory 2025.3.5.4, bracketed warm runs of direct BZip2 streams at the
default block size (level 9).
Allocation stacks from .NET EventPipe identified the eager `char[]` input
block, the two `int[]` sort buffers and the separate `short[]` move-to-front
(MTF) buffer. The writer now grows the input block as bytes, creates the
bucket table only when the large-block sort needs it, and reuses one sort
buffer for MTF symbols after sorting. No buffers are added to a shared pool.

Unprofiled managed allocation per operation, Release/net10.0 on macOS ARM64,
against `31b6d2b1`. Input is loaded once and output is discarded. The runs use
20 iterations after one warm-up, tiering disabled, in baseline/changed and
changed/baseline order. MB and kB are decimal.

| Input | Sync before → after | Async before → after |
| --- | ---: | ---: |
| Empty | 2.14 MB → 75 kB | 2.15 MB → 83 kB |
| 1 KiB random | 2.17 MB → 103 kB | 2.18 MB → 112 kB |
| 256 KiB random | 5.31 MB → 2.81 MB | 5.33 MB → 2.82 MB |
| 1,950,000 random bytes (multiple blocks) | 13.00 MB → 8.85 MB | 13.01 MB → 8.85 MB |
| 270,000 repeating text bytes | 5.41 MB → 3.77 MB | 5.42 MB → 3.78 MB |

On the 256 KiB input, the main block and sort arrays held about
5.21 MB → 2.62 MB of live buffer capacity per encoder, excluding array
headers and smaller scratch. Sync and async streams produced byte-identical
output against the baseline for all five inputs, and system `bzip2` decoded
them back to the original bytes. Larger-input timing was similar across
run orders; these are codec-only measurements.

## BZip2 decoder block index pooling

The decoder now rents the inverse-transform index (`int[]`) based on decoded
block size. It returns the table when superseded, at the end of the stream,
or on early disposal, including when the caller owns the source stream.
The symbol buffer remains unchanged.

Unprofiled results on the same macOS ARM64 Release/net10.0 setup. Each variant
ran in a fresh process, in both run orders, with tiering disabled. Cold is
the first decode or sequence. Warm is the mean of 12 sequences after two
warm-ups. Output was discarded during measurement; SHA-256 hashes were
checked separately against the original payloads. MB and kB are decimal.

| Input | Cold sync before → after | Warm sync before → after | Warm async before → after |
| --- | ---: | ---: | ---: |
| 1 KiB random | 240 kB → 241 kB | 105 kB → 101 kB | 106 kB → 102 kB |
| 256 KiB random | 1.63 MB → 1.63 MB | 1.49 MB → 445 kB | 1.49 MB → 446 kB |
| 1,950,000 random bytes (multiple blocks) | 5.09 MB → 5.68 MB | 4.95 MB → 1.35 MB | 4.96 MB → 1.35 MB |
| Mixed sequence: 1 KiB, 256 KiB, multi-block, 1 KiB | 6.79 MB → 7.38 MB | 6.66 MB → 2.00 MB | 6.66 MB → 2.01 MB |
| `Zip.bzip2.zip`, all entries (Archive API) | 2.96 MB → 3.08 MB | 2.82 MB → 2.48 MB | 839 kB → 496 kB |

Full dotMemory captures of the multi-block sync decode reported the same
4.95 MB → 1.35 MB managed allocations per operation. An EventPipe trace
sampled one 4.19 MB index allocation during warm-up and none in the following
16 decodes; symbol buffer growth was the largest remaining allocation.
The ZIP workload used a memory-backed archive, and extracted payload hashes
matched before and after. No consistent throughput change was established.
In the sync probes, the live managed heap after a forced full GC was
4.20 MB higher for the multi-block input and 5.25 MB higher for the mixed
sequence, compared with the unpooled decoder. That is consistent with
retaining one rented array per exercised bucket. These short-lived probes
do not establish long-term retention under memory pressure or concurrent
workloads.

## Zstandard async I/O attribution

Compared merge base `bbe9e6a4`, `8cf28fe0`, and an otherwise identical
`8cf28fe0` build with the three changes from `4d01d529` reversed. Used
`Tar.tar.zst` and the same 256 KiB `Random(42)` payload for all builds;
ZIP and direct codec writes used Zstandard level 3. Release/net10.0 on
macOS ARM64, tiering disabled, 40 warm-ups and 1,800 measured operations per
case. Build order was reversed for the second pass. Timings use ordinary
`MemoryStream` and asynchronous `FileStream`; a separate untimed pass
counted calls at the backing stream. File measurements either reused the
handle or opened and disposed it each operation, with fresh ZIP files
deleted on close.

| Workload | Managed B/op with I/O commit reversed → enabled | Reversed → enabled, paired means (µs/op) |
| --- | ---: | ---: |
| Direct decode, memory | 216 → 144 | 70.4 / 70.1 → 69.2 / 70.4 |
| Direct decode, file | 1,168 → 1,008 | 76.6 / 76.8 → 75.1 / 75.7 |
| Direct encode, memory | 144 → 144 | 42.7 / 42.6 → 43.2 / 44.1 |
| Direct encode, file | 1,400 → 984 | 80.4 / 80.3 → 76.2 / 83.6 |
| TAR extract, file | 29,978 → 29,368 | 236.3 / 230.3 → 231.5 / 231.8 |
| ZIP write, memory | 1,832 → 1,832 | 176.2 / 174.4 → 171.0 / 204.7 |
| ZIP write, file | 4,138 → 3,737 | 220.2 / 216.2 → 217.2 / 215.8 |
| ZIP write, fresh file | 8,999 → 8,600 | 369.5 / 353.5 → 364.1 / 361.0 |

The I/O change replaces array overloads with memory overloads; it does not
reduce read or write calls, or the bytes per call. The direct decoder
requested 131,075 bytes twice: one read delivered 64,512 bytes and one
returned EOF. The direct encoder wrote 131,591 and 130,568 bytes. ZIP added
four header, patch, and directory writes (6 writes, 262,292 bytes submitted
for a 262,279-byte file). A second ZIP control reverted only the concrete
Zstandard dispatch in `ZipWritingStream` while preserving the codec
changes; it did not allocate more on either backing stream. The file ZIP
allocation win is therefore attributable to the codec changes for this
workload. The timing differences do not justify another wrapper change.

On this fixture, TAR file extraction was faster with the I/O commit
reversed (230–236 µs vs. 265–275 µs at the merge base), so the change in
`4d01d529` does not explain most of that branch-level improvement. The
larger opportunity was format detection: `ReaderFactory.OpenAsyncReader`
without a hint read **194,095 bytes in 11 calls** on this 64,512-byte
fixture. A stack captured the extra full read in the seekable ZIP end
record search. `ReaderOptions.ExtensionHint = "tar.zst"` and
`TarReader.OpenAsyncReader` each lowered this to **129,552 bytes in 6
calls**. Both paths still decode once to validate the header and again to
extract. The TAR members matched an independent `zstd` + .NET TAR decode;
all builds wrote byte-identical ZIP archives and raw frames, checked with
Python 3.14 `zipfile` and the `zstd` CLI.
