# SharpCompress 0.51 stabilization roadmap

Reviewed the source and tests through `b80063f1` (December 26, 2026), including
the 21 merges since `05d909a1`. Results below apply to the revisions in the
linked reports. The review did not rerun the probes on `b80063f1`.

Start with [release risks](#release-risks), then [validate the candidate](#release-validation).
Track [maintenance](#maintenance) separately from [performance experiments](#conditional-performance-experiments).
The [completed studies](#completed-studies) explain earlier decisions.

## Release risks

Reproduce each case in sync and async modes before changing the implementation.
Treat confirmed silent data loss or corruption as a release blocker. For each
open risk, record the revision, fixture, API, expected and observed behavior,
and regression test in the relevant report. Remove the item here once verified,
or link the release decision and remaining risk if deferred.

- [ ] **Unreported short reads.** Repeat the [half-length reader probe](entry-failure-audit.md#short-reads-reproduced-at-05d909a1)
  on `Zip.deflate.zip` entry 5, `Arj.method4.arj` entry 2 and `Ace.store.ace`
  entry 4. All three intact entries produced 40,372 bytes. Where the length is
  reliable, premature EOF must raise an error and disposal must never retry the
  decoder. `EntryStreamFaultTests` covers errors already raised by decoders.
- [ ] **GZip, ARC and LZW.** Repeat the [other probe cases](entry-failure-audit.md#other-outcomes)
  against intact output. `GZipConcatenatedTests` and `GZipCrcExtractionTests`
  now cover damaged members and forward-only trailers. Compare entry reads
  with [checked file extraction](../../docs/FORMATS.md#gzip-members) separately:
  a missing trailer cannot establish the expected length. Record which paths
  can detect truncation and document any limits.
- [ ] **RAR entry ownership.** [`RarArchiveEntry`](../../src/SharpCompress/Archives/Rar/RarArchiveEntry.cs)
  calls `Initialize()` without cleanup on failure. The
  [async catch](../../src/SharpCompress/Archives/Rar/RarArchiveEntry.Async.cs) can lose the initialization exception
  if disposal throws. Test both failures together, dispose once and preserve
  the original exception.
- [ ] **Solid RAR continuation.** The partial reads in
  [RarMixedArchiveTests](../SharpCompress.Test/Rar/RarMixedArchiveTests.cs)
  use Reader. Close a partly read entry opened directly through the Archive API
  and verify the next dependent solid entry by hash for RAR4 and RAR5.
- [ ] **TAR truncation.** Extend `TarTruncatedEntryTests` beyond Reader.
  Compare partial direct Archive disposal with Reader at 511, 512 and 513
  bytes. Cut payload and padding separately where present. Check the first
  error survives disposal and intact input advances to the next header.
- [ ] **TAR writes.** #1579 covers `TarArchive.AddEntry` with an omitted size.
  `TarWriterShortSourceTests` checks exceptions for short and positioned
  sources. `TarWriter` still checks the byte count after copying. Check output
  position for explicit and implicit sizes at a nonzero source position. Reject
  provably short seekable sources before emitting a header where length and
  position are reliable. Keep the post-copy check for changing or forward-only
  inputs. Test subsequent writes after failure and document when output must
  be discarded.
- [ ] **ZIP PPMd ownership.** `ZipFilePart` wraps descriptor and ZIP64
  decoders in a non-disposing stream. `PpmdI1LifetimeTests` checks the cache
  directly and `ZipFilePartTests` covers volume isolation and closure.
  Trace actual disposal and dictionary identity for two same-size
  entries in classic ZIP, ZIP64 and non-seekable writer output through
  Archive and Reader, sync and async. Check bytes, next header and both
  `LeaveStreamOpen` settings. If disposal is missing, release the decoder
  exactly once while keeping the source available for the descriptor.
- [ ] **RAR decoder coverage.** #1590 and #1591 cover encrypted padding and
  split volumes. Alternate RAR5 tables and short/long entries,
  including malformed, split and solid inputs. Check checksums, cancellation
  and early close in both APIs. Identify fixtures that actually exercise RAR
  PPMd H and legacy audio suspension across solid continuation. Keep the
  [prefix and full-read controls](partial-read-results.md#acceptance-checks).

## Release validation

- [ ] Run the targeted regressions, then the full .NET 10 suite with
  [JPEG fixtures](README.md#large-jpeg-archives), all library builds and
  Windows net48 tests. Check stream ownership, API compatibility, Native AOT,
  trimming, formatting and whitespace. Record failures, skips and unavailable
  platforms before beta 5.
- [ ] Compare `21dc6911` (beta 4), `a0b5f65d` (#1571 merge) and the candidate
  on ARM64 and x64 in Release. Record variance, throughput, allocations and
  retention using identical fixtures, inline and suspended I/O. Check names,
  sizes, hashes and independent extraction outside timed runs. The
  [earlier ARM64 comparison](decoder-results.md#validation-after-merging-master)
  measured `854a6a02` and skipped 16 optional JPEG tests.

## Maintenance

- [ ] **Upgrade guidance.** Link [timestamp migration](../../docs/TIMESTAMPS.md#writing-and-upgrading)
  from the [0.51 guide](../../docs/API_CHANGES_0.50_TO_0.51.md). Reconcile the
  README and usage examples with the standalone GZip provider fallback.
  Document seekable ZIP leading data, TAR link and source-size behavior,
  concatenated streams and empty directories where callers need to act.
  Cross-check release notes, XML docs and examples against the public APIs.
- [ ] **Stream contracts.** Update [architecture](../../docs/ARCHITECTURE.md)
  and [performance guidance](../../docs/PERFORMANCE.md) with ownership, pooling,
  cache lifetime, cancellation and error precedence. Verify the reader examples
  compile and distinguish retained metadata from buffered payloads.
- [ ] **Test reflection.** #1525 added ten direct `GetField` calls across
  `LzmaScratchTests`, `Lzma2EncoderBufferTests` and `Lzma2AsyncBufferingTests`.
  Start with the private writes in `OversizedPoisonedRentUsesOnlyDeclaredPayloadBytes`.
  Prefer observable behavior, controlled pools or existing typed internals.
  Preserve oversized rental, lazy allocation, reuse and disposal checks.
  Review helper calls in `SevenZipLifetimeTests` and older tests separately.
  Explain any remaining private access; keep intentional public API inspection.
- [ ] **Planning guidance.** For substantial changes, describe the scope,
  alternatives, ownership, failure behavior, compatibility, tests, measurements
  and rollback before implementation. Add a short contributor checklist with
  an example and keep small fixes straightforward.

## Conditional performance experiments

Before adding complexity, identify the workload and compare the simplest
alternative using the [benchmark commands](README.md#running-benchmarks) and
[decision rules](allocation-guidelines.md#decision-rules-for-each-change).
Record the benefit, memory cost and decision to keep, simplify or revert.

- [ ] **Decoder reuse and async buffering.** The [archive comparison](archive-performance-results.md)
  measured several optimizations together. Isolate LZMA2 scratch reuse, 7z
  folder reuse and pooled async builders before attributing gains to each.
  Measure first use, steady state and memory held during and after concurrent
  reads. The
  [7z LZMA measurements](decoder-results.md#validation-after-merging-master)
  show higher initial heap growth and only three yielding source calls. Use
  a larger input to verify suspension inside the decoder.
- [ ] **CRC-32.** Compare Deflate's slicing-by-8 fallback with the
  `Crc32Stream` table factory and slicing-by-16 update. Share dispatch and
  remove duplicate code only if ARM64 and x64 controls hold with intrinsics
  on and off. Test vectors, split updates, offsets, tails, seeds, custom
  polynomials, byte counts, raw and complemented state and `Combine`.
  Measure small buffers, stored ZIP and Zstandard writes and stored RAR reads.
- [ ] **Cache integration.** First establish ZIP PPMd ownership above.
  Compare `ZipVolume`'s replacement provider
  registry with passing its cache through the decompression context. Adopt
  only if simpler across both enumeration paths. Preserve custom providers,
  caller options, encryption exclusions and exclusive leases. Allow one
  cleared, exact-size idle dictionary up to 16 MiB plus metadata per reader
  or archive, including split volumes. Reject incomplete and late returns.
  Repeat the [lifetime measurements](image-optimization-results.md#step-4-results)
  through ZIP, including cancellation, corrupt input, failed opens and early close.

### Benchmark tooling

Following [Giorgi Dalakishvili's investigation](https://www.giorgi.dev/dotnet/finding-hidden-performance-problems-in-dotnet/),
start with controls that should do comparable work. Use the
[first three comparisons](decoder-results.md#async-filter-7zip-lzma-and-bzip2-comparisons)
to validate the following tooling.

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

### Investigate unexplained differences in generated code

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
| TAR LZip | The yielding `Tar.tar.lz` control made 59,230 async source reads per extraction on both revisions. Investigate bounded refills while preserving the trailer and any following member. |
| Buffers (20) | Reprofile BZip2 symbol growth and selector arrays after TAR probe reuse. Compare direct multi-block, ZIP and 7Zip inputs. Measure pool misses and retained capacity for 7Zip Zstandard and TAR XZ/LZip. |
| Span searches | Profile the [remaining search candidates](span-searches.md#next-candidates-in-suggested-order) before changing any loops. Keep the aligned RISC-V scan given the dense-input regressions. |
| Simplifications | Independently test BZip2 span moves on small alphabets, ordinary `await` for RLE90 literals and repeats, buffered versus forwarded `WriteByte` on array-only and optimized streams, and shared ring replay helpers. Check byte-identical external decoding, virtual dispatch and wraparound. Earlier helper sharing slowed array reads. |

## Completed studies

| Area | Implementation and evidence |
| --- | --- |
| Allocation studies 0–11, 15–16 | [Results index](allocation-guidelines.md#completed-studies), including bounded BZip2 and LZW TAR probe replay (`TarLifetimeTests`). |
| PPMd H (17) and decoder I/O | `PpmContext.Rescale` reuses scratch. [Decoder results](decoder-results.md) cover local byte buffers, ring and multipart reads, RLE90 and pooled async builders. |
| Shrink (12) and RAR5 (18) | `HwUnshrink` reuses scratch and `UnpackBlockTables.Reset` resets existing tables. [Partial-read results](partial-read-results.md) also cover legacy RAR early writes. Shrink still decodes a whole entry for a prefix. |
| JPEG workloads | [All four changes](image-optimization-results.md) landed: passthrough `WriteByte`, ARM64 IEEE CRC-32, BZip2 move-to-front changes and ZIP PPMd I1 cache plus compact offsets. Cache reuse reduced allocations; compact offsets produced most of the time savings. |
| Stream cleanup | [Fault propagation and disposal](entry-failure-audit.md#phase-5-regression-coverage) have regression coverage. Commits `5c9fba7f`, `87b0fdbd`, `c0705a1f` and `6b15e17a` consolidated ZIP descriptor probing and decoder opening, multipart advancement and TAR alignment. |
| Decoder comparisons (#1582, #1584) | [Async filter, 7Zip LZMA and BZip2 results](decoder-results.md#async-filter-7zip-lzma-and-bzip2-comparisons) and [BCJ, RAR and span measurements](decoder-results.md#bcj-searches-and-synchronous-span-io) include the controls and limits of each comparison. |
