# Partial entry reads after PR #1545

## Results after implementation

This branch incorporates [PR #1545](https://github.com/adamhathcock/sharpcompress/pull/1545)
(`6661b7ac`), restores the next header position during lazy archive enumeration,
reuses RAR5 decode tables and ZIP Shrink scratch storage, and extends early
writes to RAR 1.5 and 2.x. Baseline measurements below are from `master`
at `21dc6911` on 2026-12-18. These comparisons measure the combined changes.

| Workload | Before | After |
| --- | ---: | ---: |
| 40-entry RAR5 scan, 16 KiB each, sync | 79.42 ms | 19.06 ms |
| Same, async | 80.25 ms | 19.56 ms |
| Allocations per scan, sync / async | 882,437 / 899,819 B | 82,320 / 99,776 B |
| Full 40-entry extraction, sync / async | 83.40 / 84.33 ms | 83.80 / 85.08 ms |
| ZIP Shrink 64 B read, sync / async allocations | 169,305 / 170,649 B | 5,683 / 7,024 B |
| RAR4 64 B read, sync | 1,694 µs | 455 µs |
| RAR5 64 B read, sync | 2,013 µs | 481 µs |
| RAR 1.5 64 B read, sync | 1,935 µs | 495 µs |
| RAR 2.x 64 B read, sync | 948 µs | 259 µs |

The 40-entry scan now consumes 64,503 of 252,959 compressed bytes per entry.
The sync 16 KiB scan ranged from 19.01 to 19.15 ms. Some full reads were
slower: single-entry RAR4 went from 1,751 to 1,804 µs and RAR 2.x from
1,051 to 1,088 µs sync. Repeat on representative archives before generalizing.
ZIP Shrink still decodes the entire entry on a prefix read.

The new `Rar15.large_entry.rar` and `Rar20.large_entry.rar` fixtures contain
262,145 literals each, verified with `rar p` 7.22. RAR 1.5 emits zeros and
exits Huffman-only mode at byte offset 65,533 to suspend mid-flag. RAR 2.x
cycles through 0–255 using eight-bit literal codes. Both exercise a one-byte
tail. Their separate baseline and updated runs used 30 operations per batch.
The updated JetBrains profiles use the names `pages-after`, `old-after`
and `shrink-after` in the artifact directory below.

## Baseline: scanning 40 entries

Reading the first 16 KiB of each entry took **95% of full extraction time**
in both sync and async runs. Opening each entry consumed all 252,959 compressed
bytes before the first read. All 40 prefixes and full outputs matched the input.

| Archive API | 64 B per entry | 16 KiB per entry (range) | Full entries | Allocated per 16 KiB scan |
| --- | ---: | ---: | ---: | ---: |
| Sync | 79.12 ms | 79.42 ms (79.32–79.79) | 83.40 ms | 882,437 B |
| Async | 79.93 ms | 80.25 ms (80.10–80.68) | 84.33 ms | 899,819 B |

This synthetic, non-solid RAR5 archive contains 40 separately compressed copies
of the same 256 KiB PR payload (10 MiB output). It models repeated entry opens;
real images, compression ratios and physical I/O can produce different results.
Created with RAR 7.22, `rar a -cfg- -m3 -md8m -mt1 -s- -ep -htc -qo- pages.rar pages/*.bin`.

## 1. Reuse RAR5 decode tables within one unpacker

On the 16 KiB scan, `DecodeNumber` and the two `Unpack5` loops accounted for
85% of sampled thread time. `RarStream.Write` accounted for 0.5%. Meanwhile,
`DecodeTable` construction accounted for **90% of sampled allocated bytes**.
Reopening an entry on the same archive still allocated 20,336 B sync / 20,616 B
async for RAR5, versus 1,376 B / 2,008 B for RAR4. These are per-open totals.

- [x] Inspect [`UnpInitData(false)`](../src/SharpCompress/Compressors/Rar/UnpackV2017/Unpack.unpack_cpp.cs).
  It runs at construction and again for each non-solid entry.
  [`UnpackBlockTables`](../src/SharpCompress/Compressors/Rar/UnpackV2017/unpack_hpp.cs)
  owns five tables, each with five arrays. Allocate once per unpacker and
  reset to fresh state on each non-solid start. Preserve solid continuation.
- [ ] Alternate entries with different tables, short and long output, and
  malformed data. Verify both APIs, checksums, cancellation and early close.
  Compare allocations on repeated opens and the 40-entry scan. Check full
  throughput in case clearing arrays offsets the allocation savings.
- [ ] Revisit lazy `RarStream` initialization only after measuring #1545.
  Open-only workloads may benefit. Deferring initialization can change error
  timing and shared unpacker state. The current scan provides little evidence
  for prioritizing a first-buffer copy optimization.

## 2. Reduce ZIP Shrink scratch allocations before rewriting the decoder

For `TEST.EXE`, sync open read just the 38-byte local header. The first 64-byte
read consumed all 25,138 compressed bytes. Async consumed both during open.
Reopening on the same archive still allocated about **164 KB per decode**.

- [x] In [HwUnshrink.cs](../src/SharpCompress/Compressors/Shrink/HwUnshrink.cs),
  measure reuse of the 8,192-entry code table (58% of sampled allocated bytes),
  the prefix bitmap recreated during partial clears (30%) and the code queue
  (10%). Reset all required state, honor logical sizes with oversized rentals
  and return scratch on every exit. Preserve `ShrinkAllocationTests` and add
  repeated partial clears with dirty buffers.
- [ ] Evaluate deferring async decode to first nonempty read separately. Verify
  cancellation and when callers see errors. This helps open-only calls; a
  prefix read would still decode the full entry.
- [ ] Defer incremental decoding until a larger workload justifies it.
  `OutputCode` accounted for 77% of thread samples. `lastDstPos` refers to
  previous output, so a streaming design needs independent dictionary storage.

## 3. Legacy RAR coverage

`Rar2.rar` and `Rar15.rar` consumed the entire compressed entry at open.
Their largest outputs are only 44 KiB. A 64 KiB threshold cannot improve them.
For fresh archives, traces also showed `ModelPpm` initialization even on these
legacy paths. If archive creation matters, evaluate lazy PPMd construction in
`UnpackV1` separately and verify PPMd, solid state and disposal.

### RAR 2.x (algorithms 20 and 26)

[`RarEntry.IsRarV3`](../src/SharpCompress/Common/Rar/RarEntry.cs) routes these
entries to `UnpackV1`. In [Unpack20.cs](../src/SharpCompress/Compressors/Rar/UnpackV1/Unpack20.cs)
and its async twin, the original loop called `oldUnpWriteBuf` only when fewer than 270 bytes
remain free in the 4 MiB window. Otherwise it writes at the end. A 256 KiB entry
can therefore finish decoding before `RarStream.Write` can request suspension.

- [x] Reuse the partial-read test pattern from #1545. Verify the fixture's actual
  algorithm and compression method. Use a low-compressibility, non-solid entry
  of at least 256 KiB; the PR's RAR4 and RAR5 fixtures exercise different loops.
- [x] Keep the window and dictionary. Replace the near-full guard with a flush when
  `((unpPtr - wrPtr) & PackDef.MAXWINMASK) >= 64 * 1024`. Reuse the existing
  suspension check in both loops. Treat 64 KiB as a target: a match can cross it.
- [x] Verify resume with a single byte remaining. Both legacy loops now track
  actual bytes remaining because `RarStream.Read` resumes only for positive `DestSize`.
- [x] Verify window wrap using temporary 4 MiB + 1 byte variants of both
  literal streams. Sync and async full reads matched independent RAR 7.22 output.
- [ ] Exercise early suspension inside audio blocks and across solid continuation.

### Gate RAR 1.5 on correct resume

[Unpack15.cs](../src/SharpCompress/Compressors/Rar/UnpackV1/Unpack15.cs) now
preserves the remaining flag bits across suspension.

- [x] Find a larger algorithm-15 fixture and compare against independently
  extracted bytes. Force suspension partway through a flag byte in a test.
- [x] Confirm flag and bit state survive resume in both implementations before
  applying the RAR 2.x threshold. Defer this change if coverage is unavailable.

## Single-entry baseline and methodology

Each operation opens a fresh archive, enumerates it, opens the chosen entry,
reads the requested output and disposes both. Times are median microseconds
per operation. Allocation columns show warm managed bytes for the 64-byte case.

| Fixture (sync) | Open only | 64 B | 16 KiB | Full | Sync B/op | Async B/op |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `Rar.large_entry.rar` | 1,696 | 1,694 | 1,675 | 1,751 | 54,719 | 58,975 |
| `Rar5.large_entry.rar` | 2,013 | 2,013 | 2,020 | 2,121 | 53,247 | 57,655 |
| `Rar2.rar` | 213 | 215 | 226 | 204 | 60,372 | 72,580 |
| `Rar15.rar` | 285 | 269 | 270 | 280 | 59,423 | 62,687 |
| `Zip.shrink.zip` | 4 | 368 | 367 | 371 | 169,305 | 170,649 |
| `Zip.deflate.zip` | 8 | 165 | 159 | 199 | 8,512 | 9,768 |

- Apple M4, macOS ARM64, .NET 10.0.16 Release, tiered compilation disabled.
  Temporary harness using the built library and repository `JetbrainsProfiler`.
  Memory-backed Archive API, caller-owned input, reused output buffers, 64 KiB
  maximum read. No Reader API, cold disk or solid archive measurements.
- Seven unprofiled batches in alternating order: 100 operations each after 30
  warmups for single entries; three scans each after two warmups for 40 entries.
  Separate repeated-open probe: 100 opens on one archive after warmup.
  `GC.GetTotalAllocatedBytes(true)` includes harness overhead and excludes
  preloading. It does not measure peak memory or the capacity of pooled buffers.
- Count source bytes after enumeration and before entry disposal. Check sync
  and async output against `rar p` or `7z x -so` outside timed runs. The first
  two fixtures contain identical 256 KiB data. The last four use the same
  45,056-byte executable. Small differences within run noise are inconclusive.
- JetBrains 2026.3.2: dotTrace Sampling, a separate Tracing run, and dotMemory
  `--use-api` with allocation collection between snapshots. Numerical stack
  shares above come from supplementary EventPipe traces (TraceEvent 3.1.21,
  zero lost events). They use the innermost SharpCompress frame on harness
  stacks, include warmup and combine sync and async. Sampling and inlining
  limit precision. The JetBrains snapshots are available for GUI inspection.
- Local temporary artifacts: `$TMPDIR/opencode/partial-reads.j8H74f/`.
  `pages`, `rar-prefix`, `rar-full`, `legacy-prefix` and `shrink-prefix` each
  have `.dmw` and `.dtp` files. Keep `.dtp.*` sidecars together. See also
  `prefix-tracing.dtp`, `baseline.csv`, `pages.csv`, `reads.csv`, `reuse.csv`,
  `stacks.txt`, `pages-stacks.txt` and `Program.cs`. These files are outside Git
  and can be removed by system cleanup.

## Acceptance checks

1. Count compressed payload bytes starting **before** opening the entry and stop
   before disposal or advancing the reader. Exclude archive metadata scans.
   On the large RAR fixture, require a 64-byte read to consume less than half
   the payload. Record 16 KiB reads as the image-header workload.
2. Compare prefixes and complete output against known bytes using 1,000-byte
   reads and reads just below, at and above 64 KiB. Cover sync and async,
   cancellation, early close, `LeaveStreamOpen` and moving to the next entry
   through the forward-only reader. Measure any required solid-stream drain
   separately.
3. Benchmark open plus prefix, full extraction and allocations against the same
   baseline with #1545 applied. Repeat runs and report variance. Investigate
   any repeatable full-extraction slowdown before merging. Keep timing out of CI.
