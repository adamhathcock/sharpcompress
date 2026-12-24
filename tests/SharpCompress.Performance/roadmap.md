# SharpCompress performance and stabilization roadmap

Reviewed at `05d909a1` (0.51 beta 4 plus 96 commits). Start with stream
correctness. For each item, add the missing regression test first, record
the revision and outcome in a results report, then remove the resolved item
here. Use the [benchmark commands](README.md#running-benchmarks) and
[decision rules](allocation-guidelines.md#decision-rules-for-each-change).

## What the review confirmed

| Area | Implementation and evidence |
| --- | --- |
| Allocation studies 0–11, 15–16 | [Results index](allocation-guidelines.md#completed-studies), including bounded BZip2 and LZW TAR probe replay (`TarLifetimeTests`). |
| PPMd H (17) and decoder I/O | `PpmContext.Rescale` reuses scratch. [Decoder results](decoder-results.md) cover local byte buffers, ring and multipart reads, RLE90 and pooled async builders. |
| Shrink (12) and RAR5 (18) | `HwUnshrink` reuses scratch and `UnpackBlockTables.Reset` resets existing tables. [Partial-read results](partial-read-results.md) also cover legacy RAR early writes. Shrink still decodes a whole entry for a prefix. |
| JPEG workloads | [All four changes](image-optimization-results.md) landed: passthrough `WriteByte`, ARM64 IEEE CRC-32, BZip2 move-to-front changes and ZIP PPMd I1 cache plus compact offsets. Cache reuse reduced allocations; compact offsets produced most of the time savings. |
| Stream cleanup | [Fault propagation and disposal](entry-failure-audit.md#phase-5-regression-coverage) have regression coverage. Commits `5c9fba7f`, `87b0fdbd`, `c0705a1f` and `6b15e17a` consolidated ZIP descriptor probing and decoder opening, multipart advancement and TAR alignment. |

## 0.51 correctness checks

- [ ] **RAR entry ownership.** `RarArchiveEntry` calls `Initialize()` without
  cleanup on failure. The async catch can lose the initialization exception
  if disposal throws. Test both failures together, dispose once and preserve
  the original exception. Extend `RarMixedArchiveTests` to close a partly
  read direct Archive entry and verify the next dependent solid entry by hash
  for RAR4 and RAR5, sync and async. Existing partial cases use Reader.
- [ ] **TAR truncation and writes.** Compare partial direct Archive disposal
  with Reader at 511, 512 and 513 bytes, cutting payload and padding separately.
  Test a nonzero source position and explicit and implicit sizes. Reject
  provably short seekable sources before emitting a header where length and
  position are reliable. Keep the post-copy check for changing or forward-only
  inputs. Test subsequent writes after failure and document when output must
  be discarded.
- [ ] **Unreported short reads.** Add sync and async regression cases for
  the [confirmed short reads](entry-failure-audit.md#short-reads-reproduced-at-05d909a1)
  in `Zip.deflate.zip`, `Arj.method4.arj` and `Ace.store.ace`.
  For each format, detect premature EOF where the
  expected length is reliable and verify disposal never retries the decoder.
  Check standalone GZip and the inconclusive ARC/LZW cases separately using
  intact output as the oracle; a missing trailer cannot establish length.
- [ ] **ZIP PPMd ownership.** `ZipFilePart` wraps descriptor and ZIP64
  decoders in a non-disposing stream. `PpmdI1LifetimeTests` checks the cache
  directly and `ZipFilePartTests` covers volume isolation and closure.
  Trace actual disposal and dictionary identity for two same-size
  entries in classic ZIP, ZIP64 and non-seekable writer output through
  Archive and Reader, sync and async. Check bytes, next header and both
  `LeaveStreamOpen` settings. If disposal is missing, release the decoder
  exactly once while keeping the source available for the descriptor.
- [ ] **Coverage gaps.** Alternate RAR5 tables and short/long entries,
  including malformed, split and solid inputs. Check checksums, cancellation
  and early close in both APIs. Identify fixtures that actually exercise RAR
  PPMd H and legacy audio suspension across solid continuation. Keep the
  [prefix and full-read controls](partial-read-results.md#acceptance-checks).

## Conditional cleanup

- [ ] **CRC-32.** Compare Deflate's slicing-by-8 fallback with the
  `Crc32Stream` table factory and slicing-by-16 update. Share dispatch and
  remove duplicate code only if ARM64 and x64 controls hold with intrinsics
  on and off. Test vectors, split updates, offsets, tails, seeds, custom
  polynomials, byte counts, raw and complemented state and `Combine`.
  Measure small buffers, stored ZIP and Zstandard writes and stored RAR reads.
- [ ] **Cache integration.** Compare `ZipVolume`'s replacement provider
  registry with passing its cache through the decompression context. Adopt
  only if simpler across both enumeration paths. Preserve custom providers,
  caller options, encryption exclusions and exclusive leases. Allow one
  cleared, exact-size idle dictionary up to 16 MiB plus metadata per reader
  or archive, including split volumes. Reject incomplete and late returns.
  Repeat the [lifetime measurements](image-optimization-results.md#step-4-results)
  through ZIP, including cancellation, corrupt input, failed opens and early close.

## Release validation

- [ ] Compare `21dc6911` (beta 4), `a0b5f65d` (#1571 merge) and the candidate
  on ARM64 and x64 in Release. Record variance, throughput, allocations and
  retention using identical fixtures, inline and suspended I/O. Check names,
  sizes, hashes and independent extraction outside timed runs.
- [ ] Run targeted tests, the full .NET 10 suite with [JPEG fixtures](README.md#large-jpeg-archives),
  all library builds and Windows net48 tests. Check formatting, whitespace,
  API compatibility and ownership. Record unresolved issues before beta 5.

## Finding hidden costs

Following [Giorgi Dalakishvili's investigation](https://www.giorgi.dev/dotnet/finding-hidden-performance-problems-in-dotnet/),
start with controls that should do comparable work. The first three cases
are BCJ memory reads, 7Zip LZMA async extraction and BZip2 async decoding.
Use those cases to validate the following tooling.

### 4. Automate paired benchmark comparisons

- [ ] Extend the existing `XzBcjBenchmarks`, `CrossFormatBenchmarks` and
  file-backed cases with matched inputs, offsets, read sizes and destinations.
  Compare array/span/memory, sync/inline async/suspended async, direct
  codec/archive/reader, seekable/forward-only and single/many-entry cases.
  Verify output, order and boundaries outside timing. Count underlying reads,
  bytes consumed and actual suspensions in a separate diagnostic pass.
- [ ] Join BenchmarkDotNet JSON rows by workload and all parameters except
  the dimension under test. Report absolute values and ratios for time and
  allocations, ns/output byte, allocated bytes per entry and per decoded MiB,
  reads per MiB and input consumed for a prefix. Flag missing pairs and
  zero denominators explicitly. Keep runtime, architecture, tiering, fixture
  revision and cold/warm runs separate.
- [ ] Publish a non-blocking comparison report. Test the report with known
  equal, regressed and missing cases. Repeat outliers in reverse order and
  apply the [decision rules](allocation-guidelines.md#decision-rules-for-each-change)
  to confirmed changes. Different APIs can have different fixed costs.

### 5. Investigate unexplained differences in generated code

- [ ] Attribute allocations and sample CPU independently. For a hot method
  and its control, run a warmed Release loop with `DOTNET_JitDisasm` set to
  the method pattern, `DOTNET_JitDisasmOnlyOptimized=1` and a separate
  `DOTNET_JitStdOutFile` per run. Confirm Tier 1 and inspect async `MoveNext`
  and indirect callees explicitly. Check boxing, dispatch, repeated bounds
  checks, stack clearing, inlining and cold exception paths.
- [ ] For suspected store-forwarding stalls, isolate narrow stores followed
  by a wider overlapping load. Compare cycles, instructions and a supported
  CPU-specific event on physical hardware with a matched control. Record
  unavailable counters as a limitation. Assembly alone cannot prove a stall.
- [ ] Change one cause at a time. Recheck the listing and adjacent benchmarks,
  then repeat untraced end-to-end runs on ARM64 and x64 where available.
  Record before/after results, rejected explanations and platform limits.

## Deferred experiments

Use fresh profiles before committing to any of these changes. The
[cross-format profile](allocation-results-15.md) predates decoder reuse.

| Area | Question and controls |
| --- | --- |
| Legacy ZIP and metadata (12–14) | Does deferring async Shrink decode help open-only calls without changing error or cancellation timing? Require a larger workload before incremental decoding. Profile Reduce and Implode async loops and isolate directory scans from payloads on many-entry ZIPs. |
| RAR (18) | Measure lazy `UnpackV1` PPMd creation separately from lazy `RarStream` initialization on stored and non-PPMd files. Check open-time errors, solid history, independent decoders and full extraction. |
| Async filters (19) | Separate `Filter.Async.cs` array copies from CPU time for 7Zip LZMA/LZMA2, Copy, ZIP LZMA and TAR LZip. Check BCJ tails, short reads, slices, non-array memory and suspension. |
| Buffers (20) | Reprofile BZip2 symbol growth and selector arrays after TAR probe reuse. Compare direct multi-block, ZIP and 7Zip inputs. Measure pool misses and retained capacity for 7Zip Zstandard and TAR XZ/LZip. |
| Simplifications | Independently test BZip2 span moves on small alphabets, ordinary `await` for RLE90 literals and repeats, buffered versus forwarded `WriteByte` on array-only and optimized streams, and shared ring replay helpers. Check byte-identical external decoding, virtual dispatch and wraparound. Earlier helper sharing slowed array reads. |
