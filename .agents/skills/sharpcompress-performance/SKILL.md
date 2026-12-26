---
name: sharpcompress-performance
description: Use when planning, implementing or reviewing SharpCompress optimizations, investigating throughput or allocation regressions, changing buffer pooling or decoder reuse, or running and interpreting benchmarks and profiles.
---

# SharpCompress performance workflow

Use this workflow to decide whether a change is worth its complexity. For
application-level API and buffer choices, see the [performance guide](../../../docs/PERFORMANCE.md).

## 1. Define the comparison

- Name the workload, the suspected cost and one change that could remove it.
  Check the [roadmap](../../../docs/roadmap.md#release-risks) for unresolved
  correctness issues and the [measurement reports](../../../tests/SharpCompress.Performance/README.md#measurement-reports)
  for earlier attempts. Reproduce the baseline on the revision under review.
- Pick an affected case and a nearby control that should stay stable. Match
  fixture, API, compression settings, offsets, read sizes, destination and work
  performed. Separate opening, prefix reads, full extraction and disposal when
  a change could move work between them.
- Use the [benchmark commands and fixtures](../../../tests/SharpCompress.Performance/README.md#running-benchmarks)
  from the repository root. For example, `ZipBenchmarks.ZipExtractArchiveApi`
  and its async counterpart read `Zip.deflate.zip` from memory. Use
  `AsyncFileBenchmarks.ExtractZipAsync` with the same fixture to investigate
  file I/O separately. Confirm actual suspension before attributing async costs.

## 2. Verify behavior outside timing

- Run focused regressions first. Compare order, names, metadata, per-entry
  sizes and hashes with known-good output. Check writer interoperability with
  an independent reader. Exercise both Archive and Reader paths where supported.
- Check short reads, nonzero starts, sliced and non-array memory, derived and
  array-only streams, replay positions and the following header. Test seekable
  and forward-only sources, cancellation, malformed input, early disposal and
  both `LeaveStreamOpen` settings. [Cleanup](../../../tests/SharpCompress.Performance/entry-failure-audit.md#error-precedence-and-lifecycle)
  must preserve the first error and release each owned resource once.
- Stop if the outputs or amounts of work differ unexpectedly. Add a regression
  for a confirmed correctness issue before optimizing. Follow the repository
  [validation requirements](../../../AGENTS.md#validation-expectations) and
  [release checks](../../../docs/roadmap.md#release-validation) for code changes.

## 3. Measure one change at a time

- Run baseline and candidate in fresh Release processes in both orders. Record
  revisions, commands, SDK, runtime, architecture, tiering, fixture and job.
  Separate cold and warm runs. Report variance, elapsed time, throughput and
  allocated bytes per operation. Keep fixture creation and verification out
  of timed runs.
- Count source reads, bytes consumed, decoder starts and actual suspensions in
  a separate diagnostic pass. For [partial reads](../../../tests/SharpCompress.Performance/partial-read-results.md#acceptance-checks),
  count input from before open through the requested prefix, then measure the
  disposal drain and next entry separately.
- Eliminate redundant decoding, passes and copies first. Prefer direct slices
  or bounded scratch owned by the stream or codec. For pooling or caching,
  follow the [ownership and retention checks](references/diagnostics.md#buffers-and-reuse).
  For [async paths](references/diagnostics.md#async-paths), measure both
  inline completion and genuine suspension.
- When timings need explanation, [profile CPU, allocations and generated code](references/diagnostics.md#profiling).
  Repeat the end-to-end comparison without instrumentation.

## Decision rules

- Aim for **at least 10% fewer allocated bytes or 5% higher throughput** on
  a representative affected case, or demonstrate a scaling or peak-memory
  improvement. Investigate repeatable slowdowns **above 3%** on controls.
- Rerun noisy results. Prefer the simpler implementation when the measured
  effect is indistinguishable from noise. Require independent evidence for
  unsafe dispatch, pinning, global caches, custom schedulers or pooled collections.
- Report baseline and candidate values, relative changes, retention costs,
  ownership guarantees, correctness checks and any untested cases or platforms.
  Recommend **retain**, **simplify**, **revert** or **investigate** and explain why.
  Keep new measurements separate from historical results.
