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
