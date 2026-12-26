# Allocation and throughput guidelines

Use the [decision rules](#decision-rules-for-each-change) for new changes.
The [roadmap](../../docs/roadmap.md) tracks open work. The numbered studies below
describe the original baselines, experiment designs and acceptance criteria.
For measured outcomes see
[steps 0–2](allocation-results.md), [steps 3–4](allocation-results-3-4.md),
[step 5](allocation-results-5.md), [step 6](allocation-results-6.md),
[step 7](allocation-results-7.md), [steps 8–11](allocation-results-8-11.md),
[step 15](allocation-results-15.md) and [step 16](allocation-results-16.md).
The studies draw on
[Ben Bowen's TinyFFR article](https://benbowen.blog/post/advanced-csharp-used-to-make-tinyffr)
and the [previous performance work](archive-performance-results.md).

## What to borrow from TinyFFR

TinyFFR has a frame loop and owns resources for the application's lifetime.
SharpCompress runs inside other applications, sometimes for a single small file,
sometimes for many concurrent streams. Use the **archive, writer, or decoder**
as the lifetime boundary. Aim for predictable memory use and fewer operations
per unit of useful work:

| Unit | Target | Technique from the article |
| --- | --- | --- |
| Byte or symbol | No temporary object per byte or symbol | Reusable scratch, contiguous input, small synchronous inner loops |
| Read or write | No second payload-sized array for an ordinary caller buffer | Write into the caller's memory; use spans for local operations |
| Block | Rebuilding a table should not allocate a new object graph every time | Precompute invariants and reuse flat, bounded workspaces |
| Entry | Pay for the name and metadata that must survive, once | Normalize once, index repeated lookups, separate scratch from results |
| Archive | One pass where possible; bounded temporary storage while streaming | Cache work locally, batch I/O, reclaim oversized scratch |

Keep public entry objects, returned strings, and caller-owned arrays independent
of reusable storage. A retained result is different from a temporary allocation.
The objective is to remove the latter and measure the cost of keeping the former.

## Baseline observations

Exploratory probes on macOS ARM64, SDK 10.0.403, .NET 10.0.14, Release,
`DOTNET_TieredCompilation=0`. A temporary console harness referenced the library
DLL. Each row is the median of seven operations after three warmups, using
`Stopwatch` and `GC.GetAllocatedBytesForCurrentThread`. All timed async calls
completed inline on the measuring thread. Inputs were prepared outside the
measurement. These are prioritization data from one machine, not BenchmarkDotNet
results, file I/O measurements, peak memory, or evidence of a speedup.

### Adding entries without compression

Create a fresh `ZipArchive.CreateArchive()`, add unique prebuilt names like
`dir/file00000.txt` or `dir\file00000.txt` with `Stream.Null` and `closeStream:
false`, close the optional pause, check `Entries.Count()` and dispose. No `SaveTo`.

| Entries | Separator | `PauseEntryRebuilding()` | Bytes/op | ms/op |
| ---: | :---: | :---: | ---: | ---: |
| 128 | `/` | Yes | 79,472 | 0.301 |
| 512 | `/` | Yes | 313,040 | 4.462 |
| 2,048 | `/` | Yes | 1,247,024 | 65.905 |
| 128 | `\` | Yes | 989,808 | 0.451 |
| 512 | `\` | Yes | 14,964,432 | 6.235 |
| 2,048 | `\` | Yes | 236,013,360 | 99.404 |
| 2,048 | `/` | No | 1,885,664 | 106.501 |
| 2,048 | `\` | No | 236,652,000 | 140.028 |

With 2,048 distinct names, a linear duplicate scan per addition makes
2,096,128 comparisons. Normalizing both sides means 4,192,256 calls. The
234,766,336-byte gap between the paused runs is exactly 56 bytes per call
for these names. Even when normalization returns the original string, the
comparisons still dominate growth. Pausing saves rebuilds, not duplicate scans.

### Reading entries

Open each `tests/TestArchives/Archives/Zip.*.zip` in a fresh `MemoryStream`
using the ZIP Archive API. Open each non-directory entry, copy to `Stream.Null`
and dispose, including archive disposal. Separately compare the concatenated
sync and async bytes within each fixture: they matched, 100,926 bytes per archive.
The last column counts requests of length one reaching a counting memory stream
in an **untimed sync** run. These are stream calls, not OS reads.

| ZIP fixture | Sync B/op | Async B/op | Sync ms | Async ms | One-byte requests |
| --- | ---: | ---: | ---: | ---: | ---: |
| `deflate` | 10,896 | 11,936 | 0.332 | 0.366 | 0 |
| `deflate64` | 86,976 | 88,016 | 0.266 | 0.277 | 0 |
| `reduce1` | 2,232,936 | 2,496,400 | 1.308 | 6.144 | 61,325 |
| `implode` | 910,488 | 1,173,984 | 0.563 | 2.838 | 22,770 |
| `ppmd` | 52,345,568 | 53,136,504 | 41.518 | 49.685 | 59,342 |

Two controls separate these costs:

- Reading 65,536 bytes from an already constructed single-part `SourceStream`
  over `MemoryStream` took **2,097,152 B** using `ReadByte()` versus **0 B**
  using `Read(scratch, 0, 1)` with one reused array. That is 32 B per call
  here. The control still makes 65,536 calls; reducing calls is a separate step.
- The three nonempty entries in `Zip.ppmd.zip` each specify a 16 MiB I1
  dictionary. Together that is 50,331,648 bytes of requested workspace.
  Removing byte-sized temporaries alone cannot solve the PPMd allocation cost.

### Isolating metadata and writing

- **Scan:** generate 2,048 empty ZIP entries with .NET `ZipArchive` and unique
  fixed-length ASCII names. Open with SharpCompress and sum `Key.Length`, without
  opening payloads. Sync scan allocated 970,088 B at length 16 and 1,658,216 B
  at length 128. The difference is 336 B/entry for 112 extra characters,
  consistent with a byte array plus a UTF-16 string. Confirm by allocation stack.
- **Write:** `ZipWriter.WriteToStream`, 256 prebuilt names, 128 zero bytes each,
  fixed timestamp, reused options and preallocated seekable `MemoryStream`,
  including finalization. Stored: 131,400 B / 0.090 ms. Deflate: 1,806,664 B /
  1.727 ms. .NET `ZipArchive` read all entries and matched the payloads.
  The roughly 6.5 kB/entry difference includes the complete codec path.

## Completed studies

- [x] 0 — Add reproducible allocation probes and the low-invocation job.
- [x] 1a — Index normalized active keys across sync and async edits, including retries.
- [x] 1b — Append to the current ordered collection without rebuilding its prefix.
- [x] 2a — Reuse lazy single-byte scratch in source and recording streams.
- [x] 2b — Reuse decoder scratch and write directly to caller memory.
- [x] 2c — Compare Reduce refill sizes and batch bounded input.
- [x] 3 — Reduce Deflate initialization work and lease the large tree-building arrays.
- [x] 4a — Decode names, comments and transient ZIP extras from bounded scratch.
- [x] 4b — Reuse local header storage and batch async central directory writes.
- [x] 4c — Combine ZIP64 patches and reuse footer and descriptor storage.
- [x] 5 — Reuse Deflate64 Huffman construction state as dynamic block count grows.
- [x] 6 — Defer PPMd I1 dictionaries, bound scratch and release decoder state.
  [Reader arena experiment](allocation-results-6.md#reader-arena-experiment):
  full clearing increased resident memory in that experiment. The later
  [ZIP I1 measurements](image-optimization-results.md#step-4-results)
  cover the bounded, volume-owned cache now used for eligible entries.
- [x] 7 — Index multipart seeks, stream ARC output and reuse bounded Zstandard TAR probes.
- [x] 8 — Size the ZIP Shrink decoding table by the code space.
- [x] 9 — Bound Reduce and Implode history by the maximum encoded distance.
- [x] 10 — Batch Implode input within known ZIP entry boundaries.
- [x] 11 — Measure Reduce follower storage separately from Shrink and share empty rows.
- [x] 15 — [Profile 7Zip, RAR, TAR wrappers and ZIP controls](allocation-results-15.md).
- [x] 16 — [Reuse successful BZip2 and LZW TAR probes](allocation-results-16.md).

### 0. Turn the evidence into repeatable benchmarks

1. Add focused `[MemoryDiagnoser]` classes under [Benchmarks](Benchmarks/).
   Start with the add and `ReadByte` cases above. Add other benchmarks with
   their changes. Keep the suite small enough to run each affected class.
   The [runner](Program.cs) sets a fixed invocation count; use a separate
   low-invocation job for expensive scaling cases.
2. Generate the inputs, names, option sets and reference output in setup.
   Measure a whole operation including disposal. Also isolate setup or hot
   loops where needed. Compare `AddEntry` with `ZipWriter` separately: the
   writer bypasses writable-archive duplicate detection.
3. Run ordinary benchmarks with default tiering. Use fresh processes for
   baseline/candidate and reverse run order. Keep runtime, input, hardware,
   compression level and provider identical. Capture CPU and allocation
   stacks separately from timings. For async I/O that suspends, use process
   allocation traces or a controlled continuation harness; thread-local
   allocation counters alone can miss work.
4. Record time, B/op, bytes/entry or bytes/MiB, throughput, GC counts and,
   when relevant, backing call count, bytes requested, seeks and output size.
   For new pooling, measure first use, warm use, alternating small/large
   workloads and 1/4/16 independent concurrent streams. Report peak and
   post-burst live heap, large-object heap and working set separately.

For context, [previous BZip2 measurements](archive-performance-results.md#bzip2-decoder-block-index-pooling)
showed a warm drop from 4.95 MB to 1.35 MB per multi-block decode **and**
4.20 MB more live heap after a full GC. A warm allocation chart alone would
miss that cost.

### 1. Remove quadratic work from writable archives

Files: [AbstractWritableArchive.cs](../../src/SharpCompress/Archives/AbstractWritableArchive.cs)
and [its async counterpart](../../src/SharpCompress/Archives/AbstractWritableArchive.Async.cs).

**1a. Index active names.** `DoesKeyMatchExisting` and its async counterpart
walk old and pending entries. `KeysMatch` normalizes both operands each time.
Use an archive-local `Dictionary<string, int>` with `StringComparer.OrdinalIgnoreCase`
for normalized key counts. Keep the ordered entry lists for enumeration and saving.

- Allocate the index only when editing. Start with new archives, then extend
  to opened archives. Preserve lazy loading: an early duplicate in an existing
  archive must not force reading a corrupt or expensive tail. Index each
  original once as the shared cache advances, tracking the indexed prefix.
  A partial, failed, or cancelled scan must be resumable without double counts.
- Normalize the candidate once, keep the original public key, and add to the
  index only after successful entry creation. Preserve the different ZIP/TAR
  and GZip rules. Skip null keys. Prefer the existing normalization initially;
  experiment with slicing before allocating only if it remains significant.
- Existing archives can contain duplicate names. Decrement only for a live
  entry actually removed, once. A second same-name entry still blocks a new
  addition. Keep removal membership separate from key equality. Test repeated
  removal, foreign entries, pending entries and remove/re-add while paused.
- Share index updates across sync/async APIs. Keep cancellation checks on
  fast paths. Avoid constructing an index on ordinary read-only enumeration.

**1b. Stop rebuilding an unchanged prefix.** After 1a, measure unpaused
adds again. Append to an already current `modifiedEntries` list when the only
change is a successful addition. Keep the existing rebuild path for initial
materialization, removals, pause completion and pending async rebuilds.
Preserve the observable collection, order, identity and async-only I/O rules.
If large removal batches still dominate, benchmark a lazily created membership
set with the existing equality semantics before changing `removedEntries`.

**Gate:** run 1, 16, 128, 512 and 2,048 entries, both separators, paused and
unpaused, ZIP and TAR, sync and async. For 512 → 2,048 target under 6× time
and allocation growth for distinct adds after both changes, and at least 90%
fewer bytes for the paused 2,048-backslash case. Check tiny archives and the
extra live index bytes explicitly. Extend `ZipArchiveDuplicateTests`,
`TarArchiveDuplicateTests` and `WritableArchiveIdentityTests`; verify saved
archives, partial enumeration, cancellation/retry and source ownership.

### 2. Remove per-byte allocations before tuning async machinery

**2a. Fix the shared sync path.** [SourceStream](../../src/SharpCompress/IO/SourceStream.cs)
inherits `Stream.ReadByte()`. Try a hand-written override using a lazy one-byte
instance buffer and the existing `Read` implementation. This keeps multipart
behavior in one place and avoids paying for scratch on bulk-only reads.
Compare with a direct fast path only if necessary. A blind call to
`Current.ReadByte()` can mishandle a part boundary. Check `SharpCompressStream`
independently for the same cost in recording, replay and passthrough modes.

**2b. Fix codec-owned scratch.** In `Compressors/Reduce/ReduceStream.Async.cs`,
`Explode/ExplodeStream.Async.cs` and `PPMd/I1/Coder.cs`, replace one-byte arrays
created inside input loops with per-decoder storage. For the `Memory<byte>`
output overloads in Reduce, Explode and `PPMd/PpmdStream.cs` (I1), eliminate
`new byte[buffer.Length]` or `new byte[count]` and copy-back. Prefer a core
that writes directly to `Memory<byte>` with local `.Span` accesses. A smaller
first change can use `MemoryMarshal.TryGetArray` with the correct slice offset
and a bounded fallback, as in [Deflate64Stream](../../src/SharpCompress/Compressors/Deflate64/Deflate64Stream.Async.cs).
Preserve zero-length, EOF, cancellation and position updates exactly once.

**2c. Reduce calls.** Once the allocation effect is measured, prototype a
small input cache in Reduce first. Compare 1, 4 and 16 KiB refills. Consume
available bytes synchronously; await only a refill. Count bytes fetched and
bytes consumed separately. Limit refills to proven remaining compressed bytes.
For unknown boundaries or a decoder that can leave input unread, keep exact
reads unless unused input can be replayed. Don't consume the next entry,
descriptor or trailer. Avoid a second buffer if an upstream cache suffices.

**Gate:** the warmed `SourceStream` control should allocate zero bytes in the
loop. Target at least 75% fewer allocated bytes in `Zip.reduce1.zip` sync
and async extraction and a substantial drop in one-byte requests after 2c.
Test Reduce factors 1–4, Implode, PPMd and Deflate controls through Archive
and Reader. Include `SourceStreamLengthTests`, empty parts, split boundaries,
early disposal, truncation, short reads and cancellation during refill.
Keep each stage independently measurable.

### 3. Reduce small-entry Deflate writer setup

In [DeflateManager](../../src/SharpCompress/Compressors/Deflate/DeflateManager.cs),
the heap, depth and literal tree now follow the lifetime of the existing
pooled buffers. Bit counts and the two small trees remain per manager.

- [x] Remove the redundant first clear of `head`, preserving reset and return
  clearing. Move `Tree.gen_codes` counters to the stack in a separate change.
- [x] Compare a compact workspace and typed rentals. Initialize logical lengths
  including sentinels and return leases on errors and disposal.
- **Deferred unless needed:** reuse a live compressor across consecutive entries.
  Scratch reuse met the allocation goal without sharing match history, counters,
  pending bits, checksums, levels, strategy, providers or stream references.

**Gate:** compare raw Deflate, GZip and ZIP, including stored controls, empty,
128 B, 1 KiB, large random and repetitive inputs. Track bytes/entry,
throughput and compressed size. For these implementation-only changes require
identical compressed bytes at fixed settings and timestamps. Verify independent
decoding, flush behavior and transitions between dissimilar entries.

### 4. Carry spans through ZIP metadata and bound writer memory

**4a. Scan.** [DirectoryEntryHeader](../../src/SharpCompress/Common/Zip/Headers/DirectoryEntryHeader.cs)
and `LocalEntryHeader` now share variable-field decoding. Scan-only, first
open and full extraction have separate benchmarks.

- [x] Start with names and comments on the default decoding path. Use small
  fixed-budget stack scratch for sync and bounded reusable memory for async.
  Decode only valid bytes. Fall back for large fields and preserve the owned
  array contract of `IArchiveEncoding.CustomDecoder`. Keep original name bytes
  until Unicode path CRC checks finish.
- [x] Inventory every extra-field consumer. Parse transient values from slices;
  retain owned bytes only where later readers need them. Compare one owned
  extra block with offsets against copying selected fields. Avoid retaining
  a large block solely for one tiny field. Preserve malformed-field handling,
  duplicate precedence, timestamps, forced encoding, AES and Zip64 semantics.

**4b. Write.** [ZipWriter.Async.cs](../../src/SharpCompress/Writers/Zip/ZipWriter.Async.cs)
reuses a local header buffer and flushes central records in bounded batches
while accumulating sizes and offsets. The entry list remains proportional to
entry count. Tests cover async-only output and partial finalization failure.

**4c. Smaller wins.** `ZipWritingStream` combines adjacent Zip64 patch
writes and reuses small footer/descriptor scratch. Since the `c3733951`
baseline, `f4c581db` has already removed the temporary CRC copy by passing
`buffer.Span` to `SlurpBlock`. Tests compare sliced non-array-backed writes
with array writes on seekable and forward-only output.

**Gate:** measure short/long names, comments and extra-heavy archives at
1, 2,048 and 65,536 entries. Report bytes/entry, backing writes and peak
temporary capacity during finalization. Test both APIs, custom decoding,
malformed/truncated input, seekable and non-seekable output, Zip64 descriptors,
empty entries, and independent readback. Compare with the existing
[ZIP profiling](../../docs/ZIP_PROFILING.md) controls.

### 5. Reuse Deflate64 dynamic tables

In [HuffmanTree](../../src/SharpCompress/Compressors/Deflate64/HuffmanTree.cs),
`CalculateHuffmanCode` creates a `uint[288]` even for 19- and 32-symbol
alphabets. A dynamic block builds three trees. First generate each reversed
code as `CreateTable` consumes it using the small next-code table. This can
remove 3,456 bytes of array payload per dynamic block plus a pass. Explicitly
initialize counters; never assume stack scratch is zeroed.

Next, only if profiles justify it, let `InflaterManaged` lazily own separate
reusable dynamic tables and code lengths. Clear stale branches and unused
tails on rebuild. Preserve shared immutable fixed trees and state across
partial header reads. Measure the separate 8 KiB input buffer per stream
before deciding whether to rent it.

**Gate:** compare fixed, stored, one dynamic and many dynamic blocks at
comparable output sizes. Plot B/op against block count. Exercise invalid
trees, missing end codes, mixed block transitions, one-byte input chunks,
window wrap and disposal in `Deflate64StreamTests`. Keep the existing
initialized history guarantees.

### 6. Treat PPMd as a memory-lifetime problem

1. Trace `PPMd/I1/Model.CreateSuccessors` and `ReduceOrder`. Both allocate
   `PpmState[MAXIMUM_ORDER]`. If hot, use separate per-model scratch:
   `ReduceOrder` can call `CreateSuccessors`, and `PpmState` contains a
   managed array reference, so it cannot be stack-allocated directly.
2. In [PpmdProperties](../../src/SharpCompress/Compressors/PPMd/PpmdProperties.cs),
   setting I1 `AllocatorSize` starts the allocator. Separate validating and
   serializing settings from acquiring the arena where useful. Preserve
   immediate `DictionarySizeLimits` validation. Lazy acquisition alone saves
   nothing when every entry is decoded. `ZipWriter` already reuses properties.
3. For sequential decoding, prototype one exclusively leased, size-matched
   arena scoped to an active reader. First prove the model drops every
   reference on reset. Never share active contexts, change dictionary size,
   or let one entry see another's data. Compare full clearing cost against
   fresh allocation. Skip reuse for oversized requests and overlapping opens.

**Gate:** report allocated, peak and retained bytes separately for single,
repeated, mixed-size and concurrent decodes. Include failed opens, cancellation,
corrupt data and early disposal. Reject global retention of large dictionaries
to improve one warm benchmark. Keep the I1 experiment isolated from H/H7Z.

### 7. Profile-driven follow-ups

- **Multipart seeks:** `SourceStream` caches lengths but `Seek` walks from
  part zero. Benchmark current-part hits first, then a lazily built prefix
  index and binary search for many-part random access. Preserve exact-boundary
  selection, unloaded parts, empty parts, `IsVolumes` and position reporting.
- **Format detection:** the [earlier I/O study](archive-performance-results.md#zstandard-async-io-attribution)
  found extra reads for unhinted compressed TAR. Recount bytes and decoder
  starts in `ReaderService` with correct, absent and wrong hints. Explore
  reusing a successful bounded probe within a single open. Require identical
  factory precedence, embedded ZIP handling, rewind and fallback behavior.
- **ARC peak memory:** `ArcLzwStream.FinishDecompression` materializes pooled
  input, decoded lists and optional RLE output as arrays. First remove the
  `Skip(1).ToArray()` copy with an input offset. Then evaluate incremental
  output and RLE state across reads. Preserve public `Decompress`, truncation
  checks and limits based on actual input, not claimed sizes.

### 8–11. Legacy ZIP follow-ups

8. **Shrink:** distinguish direct code lookup from encoder hash capacity.
   Check the highest 13-bit code, fixed and growing output and malformed inputs.
9. **History:** derive the maximum match distance from Reduce factors 1–4 and
   Implode's dictionary flag. Check wraparound with matches spanning read calls.
10. **Implode input:** count reads across table construction and payload decoding.
    Bound refills by both the substream and the compressed length. Exercise
    short reads, cancellation, sync/async switches and caller-owned tails.
11. **Reduce tables:** separate the two Reduced entries from the Shrunk entry
    in `Zip.reduce1.zip`. Measure immutable lookup data and empty follower rows
    independently of the earlier history change. Keep populated rows local.

## Decision rules for each change

For byte, character and integer scans, see the [span search guide](span-searches.md)
for examples, open candidates and dense-input controls.

- **Use a stable baseline.** Run Release builds in fresh processes in both
  orders. Record the SDK, runtime, architecture, tiering, fixtures and job.
  Separate cold and warm runs, and report variance. Trace CPU and allocation
  stacks separately from timing. Verify interoperability independently.
- **Measure the entire stream lifetime.** For [partial reads](partial-read-results.md#acceptance-checks),
  count input from before open through the requested prefix. Measure any
  disposal drain and the next entry separately. For [decoder reuse](image-optimization-results.md#step-4-results),
  report cumulative allocations, peak live bytes, idle retention and bytes
  retained after close. Compare sequential, mixed-size and concurrent use.
- **Check boundaries and dispatch.** Count decoder starts and source reads
  outside timed runs. Preserve short reads, replay positions and following
  headers. Exercise array-only and derived streams alongside span and memory
  overloads. On failure, verify that [cleanup](entry-failure-audit.md#error-precedence-and-lifecycle)
  preserves the first exception and releases owned resources exactly once.
- **Prefer deletion of work to pooling.** Try a single pass, a direct slice,
  or owner-local scratch first. Use `ArrayPool<T>` only with an explicit
  return path on success, exception, cancellation and early disposal. Use
  logical lengths, clear sensitive data and references, and finish async I/O
  before returning storage. Never size `stackalloc` from archive input.
- **Use the existing async model.** Keep `Task`/`ValueTask` contracts, measure
  inline and genuinely suspended paths, and use existing pooled builders
  only at measured suspension sites. Inspect generated sync methods when
  changing attributed methods. No span survives an `await`.
- **Control complexity.** Native slabs and pinned buffers solve GPU lifetimes
  that these workloads do not have. Custom schedulers, generic pooled
  collections, global filename caches, unsafe dispatch and bit tricks need
  independent evidence. For a bit-loop experiment, inspect generated code on
  ARM64 and x64 and require exact results with a portable fallback.
- **Verify behavior first.** Compare entry order, names, metadata, per-entry
  lengths and hashes against known-good outputs outside timed runs. Test
  cancellation, errors, `LeaveStreamOpen`, nonzero starts, sliced and
  non-array memory, and reads ending at the next entry. Use the targeted
  tests above, then the full net10.0 suite and all library targets; run
  net48 tests on Windows.
- **Merge one measured effect at a time.** For each change record commit IDs,
  inputs, setup, before/after results and retention cost. Aim for at least
  10% less allocation or 5% more throughput on a representative affected
  case, or a demonstrated scaling/peak-memory improvement. Investigate any
  repeatable slowdown over 3% on controls. Rerun noisy comparisons; if the
  effect cannot be distinguished from noise, prefer the simpler code.

Start with the existing controls from the repository root:

```sh
dotnet run -c Release --project tests/SharpCompress.Performance -- --list flat
dotnet run -c Release --project tests/SharpCompress.Performance -- --filter '*ZipBenchmarks.ZipExtractArchiveApi*' '*AsyncFileBenchmarks*'
dotnet test tests/SharpCompress.Test -c Release -f net10.0 --filter 'FullyQualifiedName~ArchiveDuplicateTests|FullyQualifiedName~WritableArchiveIdentityTests|FullyQualifiedName~SourceStreamLengthTests'
```

Keep historical results separate from new comparisons.
