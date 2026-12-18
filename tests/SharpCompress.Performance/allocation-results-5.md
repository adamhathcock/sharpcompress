# Allocation roadmap: Deflate64 dynamic tables

Release, .NET 10.0.14, Apple M4, macOS ARM64, BenchmarkDotNet 0.15.8,
default tiering. Run at `d8227b50` (baseline), `f73b1d5c` (direct codes)
and `41104a7b` (decoder-local reuse):

```sh
dotnet run -c Release --project tests/SharpCompress.Performance -- --filter '*Deflate64BlockBenchmarks*'
```

Each operation opens a memory stream, decodes 32 KiB of zeros and disposes
the decoder. Setup checks the output. Fixed and dynamic blocks use literals
only, so varying the dynamic block count changes header and table work
without changing the number of output symbols. These are synthetic probes,
not estimates of typical archive throughput.

## Allocation by block count

Warmed bytes/op, measured separately from timing using a bound `Decode`
delegate after `Setup` and 50 warmups. Divide the delta in
`GC.GetAllocatedBytesForCurrentThread()` over 200 synchronous calls by 200.
Multiply by 32 for bytes per decoded MiB.

| Blocks | Baseline | Direct codes | Reuse |
|---|---:|---:|---:|
| Stored | 8,960 | 8,960 | 8,576 |
| Fixed | 8,960 | 8,960 | 8,576 |
| Dynamic 1 | 17,496 | 13,968 | 13,976 |
| Dynamic 8 | 77,248 | 49,024 | 13,976 |
| Dynamic 64 | 555,264 | 329,472 | 13,976 |
| Dynamic 256 | 2,194,176 | 1,291,008 | 13,976 |

```mermaid
xychart-beta
    title "Dynamic blocks: baseline, direct codes, reuse"
    x-axis "Blocks" 1 --> 256
    y-axis "Bytes/op" 0 --> 2200000
    line [17496, 2194176]
    line [13968, 1291008]
    line [13976, 13976]
```

The measured slope falls from 8,536 to 5,008 to **0 bytes per additional
block**. Generating codes in place removes three `uint[288]` allocations,
including 72 bytes of array overhead. Separate `dotnet-trace` runs with
`gc-verbose,dotnet-sampled-thread-time` showed both `CalculateHuffmanCode`
and dynamic header construction on baseline stacks. The dominant allocation
samples were `UInt32[]` for codes and `Int16[]` for tables. Reuse removes
the former and bounds the latter to one set per decoder. Rebuilding and
clearing still cost CPU.

Dynamic state stays live until the decoder is released, including across
fixed blocks. It adds 5,400 bytes over the stored case, with no new pool.
The input `byte[8192]` accounts for 8,216 bytes per stream including its
header. Keep it owned: it is a fixed cost and returning a pooled array
during an outstanding async read would require additional lifetime handling.

## Timing

Fresh processes in forward and reverse commit order. Median µs/op in each
run; the first case (one dynamic block) varied substantially with tiering.
Do not infer a single-block speedup or regression from these runs.

| Blocks | Baseline | Direct codes | Reuse |
|---|---:|---:|---:|
| Stored | 5.8 / 6.2 | 5.7 / 5.9 | 5.9 / 5.9 |
| Fixed | 161 / 163 | 161 / 156 | 157 / 162 |
| Dynamic 1 | 105 / 109 | 304 / 101 | 316 / 115 |
| Dynamic 8 | 105 / 107 | 103 / 102 | 100 / 103 |
| Dynamic 64 | 204 / 209 | 185 / 188 | 176 / 174 |
| Dynamic 256 | 556 / 632 | 484 / 467 | 425 / 423 |

At 256 blocks this corresponds to 49–56, 65–67 and 74 MiB/s respectively.
BenchmarkDotNet reported 233, 133 and 0 Gen0 collections per 1,000
operations there, and 33, 33 and 0 at 64 blocks. No collections were
reported for smaller cases.
