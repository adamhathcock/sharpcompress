# Decoder performance plan

0. Update `AGENTS.md` with guidance on eliminating work, measuring retained
   memory, verifying output and applying the allocation roadmap's decision rules.
1. Reuse one byte of instance-owned scratch in the async ARJ and Squeezed
   bit readers, RLE90 reader and PPMd H stream range decoder. Check EOF,
   cancellation, bit order and repeat handling. Preserve read boundaries.
2. Reuse PPMd H rescaling scratch. Preserve heap binding, cursor independence
   and update order. Compare 7Zip PPMd sync and async extraction and check
   RAR PPMd, independent decoders and malformed inputs.
3. Add span support to `RingBuffer` to remove temporary copies for non-array
   memory. Check wraparound, sliced buffers and replay positions.
4. Decode RLE90 directly into `Memory<byte>` where available. Check legacy
   targets, partial reads and cancellation.
5. Profile async suspension before considering pooled builders. Measure both
   inline completion and suspended reads.

For each experiment compare Release allocations and throughput against the
preceding implementation using identical inputs. Verify output separately.
Follow the [roadmap decision rules](allocation-roadmap.md#decision-rules-for-each-change)
and record results and limitations. Run targeted tests and formatting checks.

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
