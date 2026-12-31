# Decoder performance results

## BCJ searches and synchronous span I/O

Compared `5265646e` with `cfc3e2e` (x86: `e6e2f108` and `6c05234`;
filter slices and BCJ2: `52f20a1`; LZMA reads: `a6895f7`; LZMA2 writes:
`cfc3e2e`). A temporary Release probe ran on macOS ARM64, SDK 10.0.405,
.NET 10 with default tiering. Each case warmed for 1.1 seconds, then ran
seven batches with at least three operations per batch. Times below are
the two process medians in microseconds per operation, rounded. Fresh
processes ran in baseline, candidate, candidate, baseline order. The
first baseline overlapped part of the test suite; compare the second
baseline for a quieter control. These are warm, combined measurements.

| Operation | Baseline µs | Candidate µs |
| --- | ---: | ---: |
| x86 conversion, `Original/exe/test.exe` | 20.78 / 19.50 | 6.71 / 6.71 |
| x86 conversion, 64 KiB random | 30.33 / 28.56 | 7.56 / 7.51 |
| x86 conversion, 64 KiB zero | 31.35 / 25.73 | 2.03 / 2.05 |
| x86 conversion, call every five bytes | 27.72 / 25.57 | 16.24 / 16.20 |
| x86 conversion, two branches per 16 bytes | 31.77 / 24.38 | 21.55 / 21.57 |
| 7Zip x86 filter, 4 KiB span | 479 / 481 | 202 / 206 |
| XZ x86 filter, 4 KiB span | 492 / 493 | 189 / 183 |
| BCJ2 literals, 4-byte span | 315 / 315 | 226 / 225 |
| BCJ2 literals, 4 KiB span | 188 / 187 | 186 / 186 |
| Compressed LZMA, 4 KiB span | 45,230 / 44,650 | 44,777 / 44,350 |
| Stored LZMA2 chunks, 4 KiB span | 50.86 / 47.41 | 35.43 / 35.35 |
| LZMA2 input buffering, 4 KiB span | 34.62 / 39.59 | 27.74 / 27.01 |

Conversion includes copying the original bytes before each call. The
two-branch case repeats the x86 pattern from `XzBcjBenchmarks`. Starting
`IndexOfAny` immediately after each operand tripled time on that pattern.
Checking nearby bytes directly and loading and storing the operand with
`BinaryPrimitives` kept both dense controls faster than baseline.

Stream reads include construction through disposal, with output at offset
five. Input was 1 MiB of `Random(42)` bytes, except for BCJ2 (64 KiB of
`01`). The stored case uses sixteen 64 KiB LZMA2 chunks. Output SHA-256
matched across builds outside timing. The write probe reset the buffer
position after each MiB to isolate copying; the chunk-boundary test checks
encoded output. No compression speedup is implied. Compressed LZMA and
large BCJ2 reads showed little change. No new pool or retained buffer was
introduced. Cold starts, x64 and Windows runtime performance remain unmeasured.

### `IndexOfAny` follow-up: RAR and BCJ2

Compared `b423d754` with the RAR (`26f8195`) and BCJ2 (`d9d2c42`) changes
on the same macOS ARM64 host, .NET 10 Release with default tiering. A
temporary probe ran baseline, candidate, candidate, baseline in fresh
processes. Each case warmed for 600 ms and measured seven batches. Values
are the two process medians in µs. Output SHA-256 matched across builds.

| Filter and input | Baseline µs | Candidate µs |
| --- | ---: | ---: |
| RAR5 E8, `test.exe` | 35.64 / 35.33 | 5.03 / 5.02 |
| RAR5 E8/E9, `test.exe` | 35.37 / 35.01 | 6.37 / 6.36 |
| RAR VM E8/E9, `test.exe` | 34.82 / 34.81 | 6.41 / 6.43 |
| RAR5 E8/E9, E8 every eight bytes | 34.29 / 34.31 | 20.61 / 20.63 |
| RAR VM E8/E9, E8 every eight bytes | 31.81 / 31.99 | 20.68 / 20.64 |
| BCJ2 random, 4 KiB reads | 191.11 / 199.22 | 15.63 / 15.45 |
| BCJ2 E8 every five bytes, 4 KiB reads | 211.96 / 224.83 | 128.52 / 128.99 |
| BCJ2 random, single-byte array reads | 244.50 / 229.35 | 217.17 / 217.24 |

The RAR probe copied each input and invoked the existing filter entry points
with file offset `0x1234567`. E8 uses `IndexOf`; E8/E9 uses `IndexOfAny`.
Searching immediately after every operand slowed the eight-byte pattern.
Checking the first eight positions directly removed that regression. The
VM retains the full offset; RAR5 wraps it at 16 MiB.

Synthetic inputs were 64 KiB, using `Random(42)` or E8 in zero-filled data.
BCJ2 included stream construction and disposal with zero control bytes
(no converted addresses). The speedup includes replacing the byte iterator.
On modern targets, a 512-byte stack buffer takes at most one main byte per
five requested output bytes. This bounds expansion without retained scratch.
Tests exercise converted addresses, split `0F` prefixes, truncation and
stream positions. These warm filter measurements do not predict whole-archive
throughput, cold starts or performance on other architectures.

**RISC-V experiment rejected.** Searching for `EF`, `17` and `97` and
rounding odd matches to the next halfword reduced random-input time by 44%.
It increased time by 90% for `EF` every four bytes, 138% every eight bytes
and 103% at odd offsets. Kept the aligned two-byte stride. Directory splitting
already uses `IndexOfAny`; signature scanning and PAX field parsing each
search for a single value at a time.

## Async filter, 7Zip LZMA and BZip2 comparisons

Compared `2ae23ec5` with `4da37151` on macOS ARM64, .NET 10 Release,
SDK 10.0.405, default tiering. A temporary harness used a 64 KiB output
slice at offset 5. Each process warmed each case for 600 ms, then took the
median of five batches of 20 operations. Ranges cover two fresh processes
per build in baseline, candidate, candidate, baseline order. Some runs
overlapped the test suite. Allocations use `GC.GetTotalAllocatedBytes(true)`.

| Async `Memory<byte>` workload | Baseline ms | Candidate ms | Allocated bytes/op before → after |
| --- | ---: | ---: | ---: |
| x86 BCJ, 1 MiB | 0.536–0.552 | 0.471–0.472 | 1,050,088 → 616 |
| `7Zip.LZMA.7z` | 6.309–6.357 | 2.049–2.199 | 74,320 → 13,064 |
| `7Zip.LZMA2.7z` | 2.102–2.213 | 2.116–2.194 | 57,816 → 12,704 |
| `Zip.bzip2.zip` | 5.457–5.563 | 4.586–4.723 | 494,749 → 494,749 |
| `Zip.lzma.zip` | 2.073–2.339 | 2.051–2.140 | 11,488 → 11,488 |

The filter used `Random(42).NextBytes` and a new decoder per operation.
The archive cases included opening, reading all entries and disposal
through `ExtractAllEntriesAsync` for 7Zip and `ReaderFactory` for ZIP.
Concatenated output from both async overloads matched sync outside timing.
With an input that yielded on each async read and returned at most 4 KiB,
BCJ took 1.217–1.259 → 0.835–0.863 ms, 7Zip LZMA took 6.872–7.104 →
2.243–2.462 ms and ZIP BZip2 took 6.232–6.608 → 4.922–4.965 ms.
Yielding simulates suspension; it does not model disk latency.

Longer checks used nine batches of 50 operations. An apparent slowdown
in synchronous 7Zip LZMA did not repeat in three isolated processes per
revision (2.047–2.097 → 2.036–2.088 ms). Yielding ZIP LZMA took
2.547–2.559 → 2.464–2.481 ms. Yielding TAR LZip took 121.6–121.8 →
120.6–120.8 ms, with 59,230 async source reads on each revision. The
7Zip LZMA case yielded only three times per extraction: the synchronous
folder open can already populate the packed stream cache.

### Isolating the changes

Separate runs disabled tiering and compared successive commits with six
warmups and 20 operations per batch, reversing overload order. Absolute
times differ from the default-tiering results above.

1. `14faa1c5`: `Filter.ReadAsync(Memory<byte>)` transforms in place and
   copies the tail directly into its window. On `7Zip.LZMA.7z` allocations
   fell from 74,720 to 29,608 bytes, while time stayed near 10.6 ms.
2. `7efd0c89`: sequential 7Zip opened the folder synchronously. #1661 has since
   made this open async and kept the gain. Capturing
   the packed stream's remaining length before initialization lets the
   existing async decoder buffer eligible inputs without requiring exact
   consumption of padding. Time fell to 3.00–3.23 ms and allocations to
   13,464 bytes. Unknown lengths on shared input still require caution.
3. `4da37151`: BZip2 output advances without an await when enough block
   symbols remain to guarantee no refill. ZIP BZip2 took 11.18–11.49 →
   4.98–5.00 ms. Block transitions still use async I/O, and async extraction
   remains slower than the 3.48–3.54 ms synchronous control.

For ongoing archive comparisons run `CrossFormatBenchmarks` with the same
fixtures. Its extraction methods and buffer sizes differ from this probe.

### Validation after merging master

Compared `59b19938` (master) with `854a6a02` (merge) on macOS ARM64,
SDK 10.0.405, .NET 10.0.16, Release, default tiering. Used the same
fixtures and output slice as above, with 800 ms warmup per case and seven
batches of 30 extractions (500 for Copy). Ran master, merge, merge, master
in fresh processes. Times are ranges of process medians. The yielding
source used `Task.Yield()` on async reads and limited reads to 4 KiB.

| Async memory read | Inline ms, master → merge | Yielding ms, master → merge | Inline bytes/op, master → merge |
| --- | --- | --- | ---: |
| BCJ, 1 MiB | 0.541–0.544 → 0.470–0.540 | 1.117–1.152 → 0.865–0.882 | 1,050,096 → 624 |
| 7Zip LZMA | 6.556–6.593 → 2.176–2.224 | 6.566–6.732 → 2.156–2.233 | 74,328 → 13,072 |
| ZIP BZip2 | 5.556–5.637 → 4.391–4.400 | 6.097–6.113 → 4.909–5.203 | 494,761 → 494,761 |
| 7Zip LZMA2 | 2.123–2.433 → 2.130–2.138 | 2.302–2.486 → 2.257–2.388 | 57,824 → 12,712 |
| ZIP LZMA | 2.059–2.129 → 2.128–2.137 | 2.350–2.634 → 2.455–2.551 | 11,496 → 11,496 |

All three changes passed the [decision rules](allocation-guidelines.md#decision-rules-for-each-change).
BCJ eliminated over 99% of allocations. The optimized `MoveNext` listing
lost both array allocation helpers. Using the mean of the two process
medians, inline throughput increased 199% for 7Zip LZMA and 27% for ZIP
BZip2. The yielding input recorded 272, 3 and 63 async source calls for
BCJ, 7Zip LZMA and ZIP BZip2 respectively on both builds. The small 7Zip
fixture can fit in the cache during synchronous folder opening; the yields
do not establish suspension inside the range decoder.

The first comparison flagged 7Zip Copy and sync LZMA control slowdowns
above 3%. With the test suite finished, repeated in four fresh processes
per revision, reversing order, using 10,000 operations per batch for Copy
and 100 for LZMA/LZMA2. Median time changes were −0.2% and under 0.1%
for sync and async Copy, −0.2% for sync LZMA and −0.4% for sync LZMA2.

**First use and retention.** Two fresh processes per fixture and revision
measured first async memory reads separately. BCJ allocated 1,051,992 →
2,520 bytes, 7Zip LZMA 604,568–616,904 → 614,000 bytes and ZIP BZip2
994,912 bytes on both builds. Cold LZMA allocations did not show the warm
savings. The buffered path can rent up to 64 KiB per active small LZMA
decoder. A separate forced-GC probe kept 1, 4 and 16 readers open together
after a 64-byte prefix, then disposed them in reverse order with wrappers
still reachable. On the first expansion from 4 to 16, live managed heap grew
by 3.02 → 3.81–3.82 MB and post-disposal growth was 3.01–3.02 → 3.94–3.96 MB.
Repeating 16 readers in the same process added 0.56 → 0.29–0.30 MB after
disposal. These are heap deltas including shared pools, not peak RSS.

**Correctness.** Across five archive fixtures, both input types and sync,
async array and async memory reads, all 156 entry records matched between
revisions (order, names, directory flags, timestamps, lengths and SHA-256).
Payloads matched the originals and independent `7zz` extraction. Both
revisions displayed replacement characters in the legacy ZIP text filename
with default settings. The .NET 10 suite passed 5,395 tests with 16 optional
JPEG skips. All library targets and net48 tests compiled; Windows and x64
runtime validation remain outstanding.

## Steps 0–2 results

Updated the guidance and implemented both scratch reuse changes. A temporary
.NET 10 Release harness on macOS ARM64 (SDK 10.0.405, tiering disabled)
compared `8c13508`, step 1 alone, then both steps. Medians of 11 operations
after four warmups, using `GC.GetTotalAllocatedBytes(true)` and `Stopwatch`.

| Step 1, 8 KiB input | Inline B/op before → after | Suspended B/op before → after |
| --- | ---: | ---: |
| ARJ | 262,240 → 136 | 3,470,000 → 3,208,168 |
| Squeezed | 262,240 → 136 | 2,350,584 → 2,094,280 |
| RLE90 | 270,544 → 8,440 | 1,253,824 → 991,720 |
| PPMd H range normalization | 262,144 → 0 | 4,279,352 → 4,016,312 |

Used `0x81` repeated, reading eight bits at a time for ARJ, individual bits
for Squeezed and one output array for RLE90. The range test reused a warmed
stream-backed coder for 4,096 pairs of a 16-bit shift and normalization.
The suspended stream yielded on each read. These are isolated decoder
measurements; scheduling dominates the suspended timings. Each reader now
retains one small array after its first async refill.

| Step 2, `7Zip.PPMd.7z` | B/op before → after | Median ms before → after |
| --- | ---: | ---: |
| Sequential | 1,274,704 → 336,016 | 42.17 → 41.92 |
| SequentialAsync | 1,321,256 → 382,568 | 72.39 → 72.50 |

Used `CrossFormatBenchmarks` with its entry order and hash checks. Eight
independent concurrent sync and async extractions also passed those checks. Repeated
in reverse order with `7Zip.Copy.7z` and `Rar.rar` controls. Timing varied
between processes; no consistent throughput gain. RAR allocated 32 extra
bytes per extraction. Each PPMd context has one extra reference and lazily
creates a single snapshot. The 7Zip fixture uses a separate range decoder.
The RAR suite passed; coverage of PPMd specifically in RAR was unconfirmed.

## Step 3 results

`RingBuffer` now copies directly between spans and its existing backing array.
The async memory path no longer rents intermediate arrays for recording or
replay. The array overloads delegate to the same implementation.

Compared `1f3e19f` with step 3 using the same Release harness settings.
Each operation read 16,384 slices of 4 KiB through an 8 KiB ring backed by
a forward-only source. Replay reset the logical position before each read.
Times are the median of three process medians per build, including reverse
order. Both warmed builds allocated zero bytes per batch for inline reads.

| 64 MiB batch | Before (ms) | After (ms) |
| --- | ---: | ---: |
| Non-array fresh | 3.358 | 2.310 |
| Non-array replay | 2.457 | 1.320 |
| Array fresh | 2.308 | 2.269 |
| Array replay | 1.395 | 1.345 |

One fresh non-array run took 3.471 ms after the change. Replay improved
in every run. With `Task.Yield()` per fresh read, both versions allocated
131,184 bytes per 1,024 reads and elapsed time varied with scheduling.
These measurements isolate stream overhead; archive throughput was not measured.

## Step 3b results

`SharpCompressStream.Read(Span<byte>)` now reads directly into the caller's
span when the factory creates a ring-buffered stream. Derived wrappers keep
the `Stream.Read(Span<byte>)` fallback so their array overrides still run.
The span and memory paths share replay and recording helpers. An experiment
sharing helpers with array reads slowed that control by about 4%, so the
array paths retain their previous implementation.

Compared `ac56a07` with step 3b using the same Release settings and 64 MiB
batches, alternating order across four processes per build. Synchronous
reads used a 4 KiB slice of stack storage and an 8 KiB ring. Mixed reads
rewound 2 KiB each time. Times are medians of process medians.

| Read path | Before (ms) | After (ms) |
| --- | ---: | ---: |
| Fresh span | 2.835 | 1.542 |
| Replay span | 1.771 | 0.732 |
| Mixed span | 2.390 | 1.168 |
| Fresh span, array-only source | 2.758 | 2.360 |
| Fresh array control | 1.478 | 1.502 |

Warmed synchronous allocations were zero in both builds. The improvement
comes from avoiding the wrapper's rental and copy. An array-only source
may still rent internally. Inline async controls varied by less than 1%;
yielding reads remained sensitive to scheduling.

## Step 3c: SourceStream

Compared `6969ee9` with direct synchronous span reads on .NET 10 using the
same Release settings and four alternating processes per build. Each batch
read 8 MiB from one `MemoryStream` or 257 unevenly split parts into a slice
of stack storage. Times are medians of process medians in microseconds.

| Slice | Parts | Span before → after | Array control before → after |
| --- | ---: | ---: | ---: |
| 64 B | 1 | 4,560 → 878 | 1,068 → 1,072 |
| 64 B | 257 | 4,563 → 877 | 1,074 → 1,076 |
| 4 KiB | 1 | 270 → 145 | 129 → 127 |
| 4 KiB | 257 | 255 → 123 | 127 → 128 |

Both versions allocated zero bytes in warmed batches. These measurements
isolate wrapper overhead. Derived `SourceStream` types retain the inherited
fallback for array overrides, and array-only parts can still rent internally.

## Step 4: RLE90 async reads

Compared `2775255` with direct `Memory<byte>` decoding and `Span.Fill` for
pending repeats. Same Release settings, four alternating processes per build.
The temporary driver read into 4 KiB slices until EOF. Inline cases used
131,072 literals or 4,096 copies of `[7, 0x90, 255]` (1,044,480 output bytes).
Times are medians of process medians. These are decoder measurements.

| Inline input and destination | µs before → after | B/op before → after |
| --- | ---: | ---: |
| Literals, array overload | 788 → 715 | 2,456 → 2,456 |
| Literals, array-backed memory | 789 → 748 | 2,456 → 152 |
| Literals, non-array memory | 787 → 748 | 2,456 → 152 |
| Repeats, array overload | 635 → 109 | 18,512 → 18,512 |
| Repeats, array-backed memory | 655 → 106 | 18,512 → 152 |
| Repeats, non-array memory | 654 → 105 | 18,512 → 152 |

Fetching `Memory.Span` per literal slowed non-array output in the first
experiment. The final version reacquires the destination span only after
an incomplete read. The array overload uses `AsTask()` to avoid a second
async state machine. Derived readers retain virtual array dispatch.

With `Task.Yield()` on every compressed byte, 512 repeat groups took
1,316 → 1,219 µs for non-array memory (194,080 → 189,472 B). For 4,096
literals that path took 3,108 → 3,220 µs (492,104 → 491,960 B), and
2,966 → 3,162 µs in a second comparison. Reacquiring the span after each
suspension remains a cost for this workload. Scheduling varied widely.

## Step 5: async suspension

Compared `d7edb8d` with method-level pooled builders on ARJ and Squeezed
refills, ARJ `ReadBitsAsync`, and PPMd H `ReadCharAsync` and
`AriDecNormalizeAsync`. Buffered bits now return a completed `ValueTask`
directly. The PPMd H stream path requests one byte directly, preserving
the original overload by framework and zero padding at EOF.

The temporary Release driver used the step 1 inputs, four warmups and 11
measurements per process, alternating four processes per build. The gated
source returned an incomplete task for each byte. The driver completed
each task after the decoder suspended and verified 8,192 resumptions.
The input control includes the cost of those tasks. Times are medians of
process medians in microseconds. Allocation totals include the input.

| Workload | Inline µs before → after | Gated µs before → after | Gated B/op before → after |
| --- | ---: | ---: | ---: |
| Input alone | 37 → 37 | 702 → 714 | 786,608 → 786,608 |
| ARJ single bits | 1,026 → 241 | 2,531 → 1,591 | 1,900,792 → 786,680 |
| ARJ eight bits per call | 1,213 → 370 | 3,473 → 2,185 | 3,014,904 → 786,680 |
| Squeezed | 991 → 204 | 2,592 → 1,544 | 1,900,792 → 786,680 |
| PPMd H stream normalization | 421 → 189 | 3,722 → 2,102 | 3,768,496 → 786,608 |
| RLE90 control | 47 → 47 | 694 → 697 | 786,848 → 786,848 |

Inline allocations stayed unchanged. RLE90 added only 240 bytes over the
gated input for the whole batch, so its builder was left alone. Pooling
alone left PPMd at 1,966,256 B/op; eliminating the one-byte fill loop
removed the remaining per-read allocation. The PPMd measurements use the
stream-backed coder directly, not a 7Zip or RAR extraction.

With `Task.Yield()` per byte, ARJ single-bit reads took 7.42 → 7.69 ms
and 7.40 → 7.72 ms on repeat, despite allocations falling from 2.08 MB to
0.98 MB. The eight-bit ARJ case improved from 9.04 to 8.38 ms. Squeezed
was within 3% and PPMd improved from 10.65 to 8.04 ms. Sync bit-reader
controls stayed within 3%. Results describe decoder loops on .NET 10;
legacy targets use the existing ordinary `ValueTask` builder polyfill.
