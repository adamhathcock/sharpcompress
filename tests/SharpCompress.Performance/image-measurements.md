# JPEG archive measurements

Baseline: `4a65b21`, Apple M4, macOS arm64, .NET 10.0.16, Release. The
[measurement command](README.md#measure-allocations-and-trace-cpu) ran the
synchronous in-memory benchmarks on 22 seeded pages (115,138,988 bytes).
The table reports the repeat batch per archive. Slow cases have one repeat;
these numbers identify candidates for further work. Repeat with BenchmarkDotNet
and more varied inputs before changing defaults.

## Where to start

### 1. Stop allocating a one-byte array for every compressed output byte

ZIP uses `CountingStream` over a non-disposing `SharpCompressStream`
([ZipWritingStream.cs](../../src/SharpCompress/Writers/Zip/ZipWritingStream.cs#L109)).
`CountingStream.WriteByte` forwards the call. `SharpCompressStream` inherits
`Stream.WriteByte`, which allocates an array for each call. The sampling trace
shows byte arrays under `SendMTFValues`, `CodeOneBlock` and `EncodeBlock`,
including the `ShiftLow → CountingStream.WriteByte → Stream.WriteByte` stack
for LZMA. The byte counts match about 32 managed bytes per compressed byte.

An isolated build forwarded `WriteByte` to the underlying stream in passthrough
mode. The benchmark destination was a `MemoryStream`.

| ZIP write | Allocated bytes before → after | Gen 0 before → after | Elapsed seconds before → after |
|---|---:|---:|---:|
| BZip2 | 3,823,389,752 → 202,863,712 | 435 → 1 | 9.53 → 9.25 |
| LZMA | 3,621,987,376 → 420,768 | 433 → 0 | 10.97 → 10.55 |
| PPMd | 3,610,183,888 → 17,537,720 | 431 → 0 | 45.26 → 44.92 |

BenchmarkDotNet independently reported 3.56, 3.37 and 3.36 GiB per baseline
write for BZip2, LZMA and PPMd respectively.

Prioritize this for GC pressure. The encoders still spend most CPU time
processing symbols. A production change should check non-passthrough behavior,
subclass overrides, disposal, counting, encryption and non-seekable output.
Destinations that inherit the base `WriteByte` may still need batching.

### 2. Use hardware-assisted IEEE CRC-32 on the common path

`CRC32.SlurpBlock` accounted for 95% of stored ZIP write samples and 36% of
Zstandard writes. `Crc32Stream.CalculateCrc` accounted for 79% of stored RAR
archive read samples. A local ARM64 prototype used `Arm.Crc32.Arm64.ComputeCrc32`
on little-endian 8-byte chunks, keeping the scalar tail and custom polynomial
path. It included the previous forwarding change.

| Operation | Baseline ms | Prototype ms |
|---|---:|---:|
| Stored ZIP write | 59.2 | 12.8 |
| Zstandard ZIP write | 144.4 | 107.4 |
| Stored RAR Archive read | 55.1 | 23.2 |
| Stored RAR Reader read | 53.0 | 20.0 |

A separate check over all JPEG bytes produced identical CRCs with the current
ZIP calculation (55.0 ms), ARM64 instructions (10.5 ms) and `System.IO.Hashing`
10.0.16 (3.9 ms), medians of 11 runs. The latter was a standalone comparison;
adoption needs an incremental-state and dependency review. Keep a portable
fallback and test non-default seeds, split buffers and tails. x86 SSE4.2
CRC32 computes CRC32C, which is incompatible with ZIP.

### 3. Replace scalar BZip2 move-to-front shifts

`GetAndMoveToFrontDecode` accounted for 76% of read samples and
`GenerateMTFValues` for 49% of write samples. In another isolated build,
the decoder moved the prefix of `yy` using overlapping `Span.CopyTo`. The
encoder located the symbol with `IndexOf` on the active alphabet and moved
the prefix the same way. Archive and Reader times fell from 8.22/8.04 s to
5.03/4.83 s. Writes took 7.80 s, versus 9.25 s with forwarding alone.
This build also included the CRC change. Test small move distances and
highly compressible data before generalizing to other workloads.

### 4. Separate PPMd dictionary lifetime from symbol processing

`Allocator.Start` accounted for about 369 MB of sampled allocation on ZIP
PPMd reads, consistent with 22 separate 16 MiB dictionaries. One exclusively
leased arena reused across sequential entries could avoid 21 allocations
(336 MiB). Follow the [lifetime checks](allocation-guidelines.md#6-treat-ppmd-as-a-memory-lifetime-problem)
for overlapping streams, resets, clearing and retained memory. The writer
already reuses an encoder allocator. For CPU, profile the masked-state loops
in `PpmContext.cs`: `DecodeSymbol2` and `EncodeSymbol2` accounted for 73% and
67% of their respective samples. A smaller scratch representation using
state offsets is worth testing independently of dictionary reuse.

## Choosing a ZIP method for these pages

Stored ZIP was 115.14 MB; the smallest output (PPMd) was 112.27 MB. For
applications controlling the output, storing JPEGs is the cheapest option
here. Zstandard achieved 112.98 MB in 144 ms where reader compatibility
permits. The repeated texture in the generated margin helps compression;
real JPEG collections can differ.

For required Deflate output, `DeflateSlow` and `longest_match` together
accounted for 83% of write samples. In a separate three-run median comparison,
the existing `SystemDeflateCompressionProvider` took 1.40 s versus 1.91 s for
the default provider with nearly identical size (112.84 MB). Its fastest
setting took 0.80 s but grew the archive to 118.86 MB. All comparison
outputs were read back and matched the original pages.

## Repeat measurements

Each cell is **process CPU ms / managed KiB allocated** for one entire
archive. Inputs and the reusable output buffer were prepared before timing.
Allocation counts measure cumulative managed allocations, excluding native
memory. They do not measure peak or retained memory.

| Method | Archive | Reader | Write |
|---|---:|---:|---:|
| Stored | 2.1 / 24 | 2.0 / 23 | 62 / 14 |
| Deflate | 97 / 39 | 68 / 37 | 1,901 / 42 |
| Deflate64 | 134 / 324 | 131 / 323 | — |
| BZip2 | 8,245 / 29,281 | 8,046 / 29,280 | 9,534 / 3,733,779 |
| LZMA | 3,600 / 46 | 3,590 / 44 | 10,974 / 3,537,097 |
| PPMd | 72,002 / 361,230 | 69,575 / 361,246 | 45,258 / 3,525,570 |
| XZ | 914 / 85 | 917 / 78 | — |
| Zstandard | 7.2 / 29 | 6.1 / 27 | 164 / 17 |
| Stored RAR | 59 / 56 | 53.5 / 54 | — |

Profiles used `dotnet-trace` 10.0.750501 with sampled managed stacks and GC
allocation ticks in separate runs. Percentages are shares of sampled leaf
frames on the synchronous workload thread within each operation. Inlining
can move attribution to callers. The combined prototype passed all 16 image
tests and `7zz t` on all seven generated ZIPs. These checks cover the image
workload only. All library prototypes were temporary; the baseline
measurements use the unchanged library.
