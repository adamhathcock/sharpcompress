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

1. **BZip2 writer scratch.** This is the outstanding fourth proposal from
   the historical report. The 256 KiB random ZIP write still allocated
   ~5.35 MB at `45266c2e`. Profile `EnsureSortStructures` on HEAD first.
   Consider reuse only if sort/MTF buffers still dominate; compare at the
   same block size, verify a round trip and compressed size, and measure
   retained memory as well as allocated bytes.
2. **ZStandard I/O attribution.** File-backed TAR extraction and ZIP writing
   both changed timing direction on recheck. Compare the same payload and
   codec settings against file and memory streams; count calls and bytes per
   call. Change a wrapper only if the paired measurements isolate its cost.
3. **Secondary allocation targets.** Profile Deflate64 dynamic Huffman
   tables only after measuring the pooled window. For sync ZIP, use a
   many-entry fixture to separate directory scan cost from payload decoding
   before proposing another header optimization.
