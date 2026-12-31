# Allocation and throughput studies

Use the [performance workflow](../../.agents/skills/sharpcompress-performance/SKILL.md) for new changes.
The [roadmap](../../docs/roadmap.md) tracks open work. This page records what
the numbered studies changed and which experiments failed. Their measurements
described older revisions and were removed, along with the October 2026 RAR,
ZIP, XZ and 7z profiles from `docs/`. See the Git history for the originals.

## Completed studies

- 0 — Reproducible allocation probes and the low-invocation `--scaling` job.
- 1 — Writable archives index normalized active keys and append without
  rebuilding the entry list, so adds no longer scale quadratically.
- 2 — Source streams and decoders reuse byte scratch. Reduce batches bounded input.
- 3 — Deflate leases its three largest tree-building arrays.
- 4 — ZIP metadata is decoded from bounded scratch. Async central directory
  writes are batched in 64 KiB blocks.
- 5 — Deflate64 reuses Huffman tables, so allocation no longer grows with
  dynamic block count.
- 6 — PPMd I1 defers its dictionary and releases it on disposal. ZIP adds a
  [bounded cache](image-optimization-results.md#step-4-results).
- 7 — Multipart seeks are indexed, ARC output is streamed and Zstandard TAR
  probes are replayed.
- 8–11 — Shrink, Reduce and Implode size their tables and history by what the
  format can encode. Implode batches bounded input.
- 15 — Cross-format profile. Its RAR5 table, PPMd H and TAR probe leads were
  implemented; the [roadmap](../../docs/roadmap.md#deferred-experiments) tracks the rest.
- 16 — BZip2 and LZW TAR probes keep their decoder instead of starting twice.

## Rejected or deferred experiments

- **Paged PPMd I1 dictionary: rejected.** Backing the dictionary with lazy
  64 KiB pages cut `Zip.ppmd.zip` from 48 to 1.9 MiB, but slowed compressible
  1 MiB inputs by more than 50%. Keep flat addressing in the symbol loop. A
  dictionary cannot be shrunk to the file size: its bounds decide when the
  model restarts, which changes the decoded bytes.
- **Compact Deflate workspace: rejected.** One overlaid array saved 16 bytes
  per encoder over typed rentals and needed casts and manual offsets.
- **Reusing a live Deflate compressor across entries: deferred.** Leasing the
  scratch arrays met the goal without sharing history or checksums.
- **Larger Reduce refills: rejected.** 4 and 16 KiB were no faster than 1 KiB.
- **Zstandard memory overloads:** they save allocations on file I/O but do not
  change the number of reads or writes, and gave no consistent speedup.
- **RAR3/4 key derivation: unchanged.** It dominates the roughly 35 MB allocated
  per encrypted-header scan. A rewrite needs separate correctness work.
- **Checksum lookup tables: do not pool.** They are cached and shared, so there is
  no per-block allocation to remove, and live checksum streams still use them.

## Unresolved lead

**Deflate decoding was slower than .NET.** On 200 MiB of output in October 2026,
without CRC work, raw extraction took 163–169 ms versus 102–103 ms for the
native-backed `System.IO.Compression`. Stored entries were close, which points to
the inflater rather than the ZIP container. Later allocation work did not show
that the gap closed. Measure the inflater separately from stream and copy costs.

## Profiling traps

- Test Reader on forward-only input too. Seekable benchmarks missed a ring buffer
  path that allocated as much as the compressed payload.
- Async array reads allocate a `Task<int>` for most result sizes. Tiny reads make
  this dominate, so compare them with the `Memory<byte>` overload.
- Sampled thread time includes waits. A large `Monitor` or memory-clearing share
  is not proof of CPU cost. Never remove required initialization because of it.

## Known retention costs

- An archive or reader with ZIP PPMd entries keeps one dictionary of up to 16 MiB.
  Clearing it makes [small entries slower](optimization-review.md#ppmd-dictionary-cache-and-small-entries).
- RAR quick decode tables add about 7 KB per decoder.
- BZip2 decoding rents its block index. After a multi-block decode the shared
  pool held about 4 MB more than without pooling.
- The Deflate leases total 144 KiB of arrays for 16 concurrent encoders.
- An open compressed TAR reader keeps its decoder and one header block until
  disposal, even before the first entry is read.

### 6. Treat PPMd as a memory-lifetime problem

Prove that the model drops every reference on reset before reusing a
dictionary. Never share active contexts, change the dictionary size or let one
entry see another's data. Skip reuse for oversized requests and overlapping
opens. Compare the cost of clearing with a fresh allocation, and keep short
decodes as a control: a full clear touches pages they never need.

Report allocated, peak and retained bytes separately for single, repeated,
mixed-size and concurrent decodes. Include failed opens, cancellation, corrupt
data and early disposal. Keep I1 experiments isolated from H/H7Z, and include a
compressible input that fills the dictionary. The `--ppmd-lifetime` command
runs the direct-decoder cases.

## Decision rules for each change

The [decision rules](../../.agents/skills/sharpcompress-performance/SKILL.md#decision-rules)
apply to new comparisons.
