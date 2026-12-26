# SharpCompress 0.51 stabilization and maintainability roadmap

**Next: reproduce the [unreported short reads](#release-risks) on the release
candidate.** Resolve confirmed correctness failures before starting new
performance experiments.

## Work order

The phases below are in priority order. Phase numbers match the original plan.
Keep each change independently reviewable. Update the status here and link
the supporting tests, measurements or release decision.

| Phase | Status | Completion criteria |
| --- | --- | --- |
| 1. [Consolidate the roadmap](#completed-phases) | Complete | Contributors can find open risks, evidence and verification steps in one place. |
| 2. [Reconcile public documentation](#completed-phases) | Complete | Callers can find upgrade instructions and examples for the reviewed behavior changes. |
| 5. [Resolve correctness risks](#release-risks) | Next | Each confirmed problem has a regression and a fix or a documented release decision. |
| 3. [Review reflection](#reflection-policy) | Open | Private access has a documented reason and the tests still cover ownership and reuse. |
| 4. [Audit optimization complexity](#optimization-review) | Open | Each optimization has a decision backed by reproducible evidence. |
| 6. [Improve contribution guidance](#planning-guidance) | Open | Contributors have a short planning checklist and a worked example. |

Run [release validation](#release-validation) on the candidate. Keep
[conditional experiments](#conditional-performance-experiments) and
[deferred experiments](#deferred-experiments) separate from release checks.
The [review baseline](#review-baseline) and [completed studies](#completed-studies)
give the context for these priorities.

## Release risks

Reproduce each case in sync and async modes against the candidate. Check what
recent fixes already cover and add a failing regression before changing code.
Treat confirmed silent data loss or corruption as a release blocker. For each
open risk, record the revision, fixture, API, expected and observed behavior,
and regression test in the relevant report. Remove the item here once verified,
or link the release decision and remaining risk if deferred.

- [ ] **Unreported short reads.** Repeat the [half-length reader probe](../tests/SharpCompress.Performance/entry-failure-audit.md#short-reads-reproduced-at-05d909a1)
  on `Zip.deflate.zip` entry 5, `Arj.method4.arj` entry 2 and `Ace.store.ace`
  entry 4. All three intact entries produced 40,372 bytes. Where the length is
  reliable, premature EOF must raise an error and disposal must never retry the
  decoder. `EntryStreamFaultTests` covers errors already raised by decoders.
- [ ] **GZip, ARC and LZW.** Repeat the [other probe cases](../tests/SharpCompress.Performance/entry-failure-audit.md#other-outcomes)
  against intact output. `GZipConcatenatedTests` and `GZipCrcExtractionTests`
  now cover damaged members and forward-only trailers. Compare entry reads
  with [checked file extraction](FORMATS.md#gzip-members) separately:
  a missing trailer cannot establish the expected length. Record which paths
  can detect truncation and document any limits.
- [ ] **RAR entry ownership.** [`RarArchiveEntry`](../src/SharpCompress/Archives/Rar/RarArchiveEntry.cs)
  calls `Initialize()` without cleanup on failure. The
  [async catch](../src/SharpCompress/Archives/Rar/RarArchiveEntry.Async.cs) can lose the initialization exception
  if disposal throws. Test both failures together, dispose once and preserve
  the original exception.
- [ ] **Solid RAR continuation.** The partial reads in
  [RarMixedArchiveTests](../tests/SharpCompress.Test/Rar/RarMixedArchiveTests.cs)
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
  [prefix and full-read controls](../tests/SharpCompress.Performance/partial-read-results.md#acceptance-checks).

## Release validation

- [ ] Verify documentation against the public APIs and referenced revisions.
  Compile changed examples and check local links, anchors and whitespace.
- [ ] Run the targeted regressions, then the full .NET 10 suite with
  [JPEG fixtures](../tests/SharpCompress.Performance/README.md#large-jpeg-archives), all library builds and
  Windows net48 tests. Check stream ownership, API compatibility, Native AOT,
  trimming, CSharpier formatting and whitespace. Record failures, skips and unavailable
  platforms before beta 5.
- [ ] Compare `21dc6911` (beta 4), `a0b5f65d` (#1571 merge) and the candidate
  on ARM64 and x64 in Release. Record variance, throughput, allocations and
  retention using identical fixtures, inline and suspended I/O. Check names,
  sizes, hashes and independent extraction outside timed runs. The
  [earlier ARM64 comparison](../tests/SharpCompress.Performance/decoder-results.md#validation-after-merging-master)
  measured `854a6a02` and skipped 16 optional JPEG tests.

## Reflection policy

Keep dynamic member lookup out of production by default. Public API,
compatibility and service composition tests can inspect metadata when that
is what they verify. Keep benchmark setup that uses reflection outside timed
regions. Document why any remaining private lookup or mutation is necessary.

- [ ] Start with the private writes in `OversizedPoisonedRentUsesOnlyDeclaredPayloadBytes`
  in [Lzma2AsyncBufferingTests](../tests/SharpCompress.Test/Streams/Lzma2AsyncBufferingTests.cs).
  Then review the other string-based lookups from #1525 in that file,
  [Lzma2EncoderBufferTests](../tests/SharpCompress.Test/Streams/Lzma2EncoderBufferTests.cs)
  and [LzmaScratchTests](../tests/SharpCompress.Test/Streams/LzmaScratchTests.cs).
- [ ] Prefer observable behavior, instrumented streams, controlled pools or
  existing typed internals available through `InternalsVisibleTo`, such as
  `FastBufferLen`, `BufferCapacity` and `ReusableLzma2Window`. Avoid adding
  public APIs or a production property for each test assertion.
- [ ] Preserve lazy allocation, ownership, reuse, cancellation, oversized
  rental and disposal coverage. Move performance-only assertions to benchmarks
  only when they provide equivalent evidence.
- [ ] Review the helper in [SevenZipLifetimeTests](../tests/SharpCompress.Test/Streams/SevenZipLifetimeTests.cs)
  and older RAR, TAR, XZ, LZMA and 7z reflection separately.

## Optimization review

For each area, record the problem, measured benefit, added complexity, retained
memory and ownership guarantees. Decide whether to retain, simplify, revert or
investigate further. Compare one change at a time using the
[decision rules](../tests/SharpCompress.Performance/allocation-guidelines.md#decision-rules-for-each-change).
Verify that simplifications preserve stream behavior and measured performance.

- [ ] LZMA and LZMA2 scratch buffer ownership and lazy initialization.
- [ ] 7z folder reuse, metadata and invalidation of earlier entry streams.
- [ ] ZIP batching, data descriptors and PPMd caching.
- [ ] RAR partial reads and adaptive decode tables.
- [ ] TAR probe reuse and entry alignment.
- [ ] Shared stream pooling, cancellation, cleanup and error propagation.
- [ ] Pooled async builders and [generated sync methods](SYNC_METHOD_GENERATION.md).

## Planning guidance

- [ ] Add a short checklist and example to the contribution and pull request
  guidance. Use it before substantial changes involving multiple formats,
  shared streams, pooling, caching, public APIs, dependencies or performance.
  Keep small fixes straightforward.
- [ ] Cover the problem, scope, constraints, design alternatives, ownership,
  failure behavior, compatibility, documentation, tests, measurements,
  acceptance criteria and rollback.

## Conditional performance experiments

Before adding complexity, identify the workload and compare the simplest
alternative using the [benchmark commands](../tests/SharpCompress.Performance/README.md#running-benchmarks).
Record the results as part of the [optimization review](#optimization-review).

- [ ] **Decoder reuse and async buffering.** The [archive comparison](../tests/SharpCompress.Performance/archive-performance-results.md)
  measured several optimizations together. Isolate LZMA2 scratch reuse, 7z
  folder reuse and pooled async builders before attributing gains to each.
  Measure first use, steady state and memory held during and after concurrent
  reads. The
  [7z LZMA measurements](../tests/SharpCompress.Performance/decoder-results.md#validation-after-merging-master)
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
  Repeat the [lifetime measurements](../tests/SharpCompress.Performance/image-optimization-results.md#step-4-results)
  through ZIP, including cancellation, corrupt input, failed opens and early close.

### Benchmark tooling

Following [Giorgi Dalakishvili's investigation](https://www.giorgi.dev/dotnet/finding-hidden-performance-problems-in-dotnet/),
start with controls that should do comparable work. Use the
[first three comparisons](../tests/SharpCompress.Performance/decoder-results.md#async-filter-7zip-lzma-and-bzip2-comparisons)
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
  apply the [decision rules](../tests/SharpCompress.Performance/allocation-guidelines.md#decision-rules-for-each-change)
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
[cross-format profile](../tests/SharpCompress.Performance/allocation-results-15.md) predates decoder reuse.

| Area | Question and controls |
| --- | --- |
| Legacy ZIP and metadata (12–14) | Does deferring async Shrink decode help open-only calls without changing error or cancellation timing? Require a larger workload before incremental decoding. Profile Reduce and Implode async loops and isolate directory scans from payloads on many-entry ZIPs. |
| RAR (18) | Measure lazy `UnpackV1` PPMd creation separately from lazy `RarStream` initialization on stored and non-PPMd files. Check open-time errors, solid history, independent decoders and full extraction. |
| TAR LZip | The yielding `Tar.tar.lz` control made 59,230 async source reads per extraction on both revisions. Investigate bounded refills while preserving the trailer and any following member. |
| Buffers (20) | Reprofile BZip2 symbol growth and selector arrays after TAR probe reuse. Compare direct multi-block, ZIP and 7Zip inputs. Measure pool misses and retained capacity for 7Zip Zstandard and TAR XZ/LZip. |
| Span searches | Profile the [remaining search candidates](../tests/SharpCompress.Performance/span-searches.md#next-candidates-in-suggested-order) before changing any loops. Keep the aligned RISC-V scan given the dense-input regressions. |
| Simplifications | Independently test BZip2 span moves on small alphabets, ordinary `await` for RLE90 literals and repeats, buffered versus forwarded `WriteByte` on array-only and optimized streams, and shared ring replay helpers. Check byte-identical external decoding, virtual dispatch and wraparound. Earlier helper sharing slowed array reads. |

## Review baseline

The December 12–26, 2026 review covered `510a67b9..b80063f1` on `master`:
66 first-parent merges and 487 changed files. Library C# grew by 3,227 lines
(8,128 added, 4,901 removed), unit tests by 10,376, benchmarks by 1,822 and
performance documentation by 3,007. Of the 55 merges that changed library C#,
51 changed unit tests and 31 changed no Markdown.

The review found no new dynamic member lookup in the shipping library.
Direct `GetField` calls in unit tests rose from 28 to 38, all ten additions
in #1525. `SetValue` calls rose from six to seven.

The initial review was static. The measurements and failure reproductions
below apply to the revisions in their reports. The review did not rerun the
probes on `b80063f1`.

## Completed phases

- **Phase 1 (`e47086e9`).** Reconciled the roadmap with the 21 merges since
  `05d909a1`. Separated release risks and missing regressions from maintenance,
  experiments and completed studies. Linked the roadmap from the
  [contribution guidance](../README.md#want-to-contribute) and [architecture guide](ARCHITECTURE.md).
- **Phase 2 (`71069829`).** Updated the [migration guide](API_CHANGES_0.50_TO_0.51.md)
  and [release notes](RELEASE_NOTES.md) for [timestamp changes](TIMESTAMPS.md#writing-and-upgrading),
  empty directories, TAR links, source sizes and failed writes. Aligned the
  [format notes](FORMATS.md) and [examples](USAGE.md) on prefixed ZIPs,
  concatenated streams and the standalone GZip provider fallback. Corrected
  XML comments and compiled the revised examples. See [stream ownership and failures](ARCHITECTURE.md#stream-ownership-and-failure-handling)
  and [performance guidance](PERFORMANCE.md) for decoder lifetime, pooling,
  cancellation and memory use.

## Completed studies

| Area | Implementation and evidence |
| --- | --- |
| Allocation studies 0–11, 15–16 | [Results index](../tests/SharpCompress.Performance/allocation-guidelines.md#completed-studies), including bounded BZip2 and LZW TAR probe replay (`TarLifetimeTests`). |
| PPMd H (17) and decoder I/O | `PpmContext.Rescale` reuses scratch. [Decoder results](../tests/SharpCompress.Performance/decoder-results.md) cover local byte buffers, ring and multipart reads, RLE90 and pooled async builders. |
| Shrink (12) and RAR5 (18) | `HwUnshrink` reuses scratch and `UnpackBlockTables.Reset` resets existing tables. [Partial-read results](../tests/SharpCompress.Performance/partial-read-results.md) also cover legacy RAR early writes. Shrink still decodes a whole entry for a prefix. |
| JPEG workloads | [All four changes](../tests/SharpCompress.Performance/image-optimization-results.md) landed: passthrough `WriteByte`, ARM64 IEEE CRC-32, BZip2 move-to-front changes and ZIP PPMd I1 cache plus compact offsets. Cache reuse reduced allocations; compact offsets produced most of the time savings. |
| Stream cleanup | [Fault propagation and disposal](../tests/SharpCompress.Performance/entry-failure-audit.md#phase-5-regression-coverage) have regression coverage. Commits `5c9fba7f`, `87b0fdbd`, `c0705a1f` and `6b15e17a` consolidated ZIP descriptor probing and decoder opening, multipart advancement and TAR alignment. |
| Decoder comparisons (#1582, #1584) | [Async filter, 7Zip LZMA and BZip2 results](../tests/SharpCompress.Performance/decoder-results.md#async-filter-7zip-lzma-and-bzip2-comparisons) and [BCJ, RAR and span measurements](../tests/SharpCompress.Performance/decoder-results.md#bcj-searches-and-synchronous-span-io) include the controls and limits of each comparison. |
