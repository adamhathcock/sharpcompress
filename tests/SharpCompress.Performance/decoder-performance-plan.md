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
