# SharpCompress performance diagnostics

## Buffers and reuse

1. Identify the owner, maximum live size and release point for each buffer.
   Keep returned entries, strings and caller-owned arrays independent of
   reusable storage. Never size `stackalloc` from archive input.
2. When repeated allocation is costly and existing scratch cannot be reused,
   consider `ArrayPool<T>.Shared`. Rentals may be oversized and contain stale
   data. Track logical and initialized lengths separately from capacity.
3. Decide how every read gets initialized, including short reads, malformed
   input, lookahead and async resumes. For codec state that assumes zeros,
   use `pool.RentCleared(length)` from `SharpCompress.Compressors`. Include
   required padding in `length`. For scratch filled before use, keep `Rent`
   and consume only the written slice. Clearing on return cannot guarantee
   initialization for the next renter: other pool users may skip it.
4. For large dictionaries, validate distances against both the configured
   window and initialized history where the format requires it. Reset history
   on independent streams, preserve it across solid continuations, and copy
   only valid history on growth. Test with an injected pool that returns
   oversized arrays filled with a marker. Exercise reset, growth and wrap.
   Measure small inputs with large declared dictionaries before adding a
   full-window clear. Never remove required initialization for speed.
5. Finish pending I/O before returning a rental. Clear sensitive data and
   references. Return it to the same pool exactly once in `finally` or on
   owner disposal, including failure, cancellation and early close. Test
   oversized rentals, incomplete fills and late returns after cache closure.
6. Compare cumulative allocations, peak live bytes, idle retention and bytes
   retained after disposal. Exercise first use, warm reuse, mixed sizes and
   concurrent streams. Fewer allocations can hide higher retention. See the
   [PPMd lifetime measurements](../../../../tests/SharpCompress.Performance/image-optimization-results.md#step-4-results).

## Async paths

Measure synchronous completion and actual suspension separately. A file read
can complete inline. Use a yielding source to exercise suspension and count
where it occurs. Thread-local allocation counters can miss work after a
continuation switches threads.

Keep existing `Task` and `ValueTask` contracts. Use pooled builders only when
profiling attributes allocations to frequent suspension. Apply the attribute
to the individual async method:

| Return type | Attribute |
| --- | --- |
| `ValueTask` | `[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]` |
| `ValueTask<T>` | `[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]` |

Consume each pooled `ValueTask` once. Keep spans local to synchronous work.
For `[CreateSyncVersion]`, inspect and test the [generated sync method](../../../../docs/SYNC_METHOD_GENERATION.md)
as well. Verify that cancellation cannot expose an uninitialized buffer tail.

## Profiling

- Collect allocation stacks and CPU samples separately from each other and
  from timing. Restrict samples to the operation under test. The benchmark
  project documents [profiler options](../../../../tests/SharpCompress.Performance/README.md#jetbrains-profiler-integration)
  and [image trace boundaries](../../../../tests/SharpCompress.Performance/README.md#measure-allocations-and-trace-cpu).
- For scan changes, compare sparse, dense and absent matches using the
  [span search controls](../../../../tests/SharpCompress.Performance/span-searches.md).
- For an unexplained hot method, run it and its control in warmed Release
  loops. Set `DOTNET_JitDisasm` to the method pattern,
  `DOTNET_JitDisasmOnlyOptimized=1` and a separate `DOTNET_JitStdOutFile`
  per run. Confirm Tier 1. Inspect async `MoveNext` and indirect callees for
  boxing, dispatch, bounds checks, stack clearing, inlining and exception paths.
- For suspected store-forwarding stalls, isolate narrow stores followed by a
  wider overlapping load. Compare cycles, instructions and a supported CPU
  event on physical hardware with a matched control. Assembly alone cannot
  establish a stall. Record unavailable counters and rejected explanations.
- Change one cause, recheck the listing and adjacent benchmarks, then repeat
  untraced runs on ARM64 and x64 where available. For bit-loop optimizations,
  check exact results, inspect both architectures and retain a portable fallback.
