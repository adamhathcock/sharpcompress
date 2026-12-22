# JPEG archive optimization plan

Use the [baseline measurements](image-measurements.md) and the
[profiling commands](README.md#measure-allocations-and-trace-cpu). Keep the
same 22 JPEGs across revisions. Measure each change independently in Release
and keep fixture generation, hashing and trace collection out of timed runs.

## 1. Eliminate per-byte allocations in passthrough writes

- Forward `WriteByte` through the non-disposing `SharpCompressStream`
  wrapper. Preserve virtual `Write` dispatch for subclasses and existing
  behavior for buffered and read-only streams.
- Check byte counts, stream ownership, exceptions, seekable and non-seekable
  output, encrypted ZIPs and the full image round trips.
- Compare `Write.BZip2`, `Write.LZMA` and `Write.PPMd` with the baseline.
  Look for the disappearance of roughly 32 allocated bytes per compressed
  byte and hundreds of Gen 0 collections. Check CPU time separately.
- Keep batching for destinations that inherit `Stream.WriteByte` as a
  separate experiment if profiles still show material allocation there.

### Step 1 results

The direct forwarding path applies only to the factory-created passthrough
wrapper. Derived types retain `Stream.WriteByte` dispatch through their virtual
`Write` method. On the same Apple M4 and .NET 10 JPEG workload, the repeat
phase of `--measure-images Write.BZip2 Write.LZMA Write.PPMd` showed:

| ZIP writer | Allocated bytes before → after | Gen 0 before → after | Process CPU seconds before → after |
|---|---:|---:|---:|
| BZip2 | 3,823,389,752 → 202,864,384 | 435 → 1 | 9.53 → 9.11 |
| LZMA | 3,621,987,376 → 420,768 | 433 → 0 | 10.97 → 10.36 |
| PPMd | 3,610,183,888 → 17,537,720 | 431 → 0 | 45.26 → 43.91 |

Each repeat measured one archive written to a preallocated `MemoryStream`.
The large allocation reduction is the primary result. The small CPU changes
need repeated measurements before drawing conclusions. All 5,043 .NET 10
tests passed with the fixtures enabled, and `7zz t` verified all seven ZIPs.

## 2. Accelerate IEEE CRC-32

Prototype a shared hardware-assisted path for the default polynomial. Keep
portable and custom-polynomial handling. Verify incremental state, arbitrary
seeds, offsets, short tails and known vectors across target frameworks.
Compare stored ZIP writes, Zstandard writes and stored RAR reads on ARM64
and x64. Check dependency and compatibility costs before choosing a library
or intrinsics.

### Step 2 results

The .NET 8+ ARM64 path uses the runtime's IEEE CRC-32 instructions without
additional dependencies. Other platforms and custom polynomials retain the
existing table implementations. On the M4 the repeat batch took 12.1 ms for
stored writes, 112.1 ms for Zstandard writes, and 22.9/19.2 ms for stored RAR
Archive/Reader reads (baseline: 59.2, 144.4 and 55.1/53.0 ms). CRC tests
passed with intrinsics enabled and disabled. No x64 host was available.

## 3. Optimize BZip2 move-to-front processing

Measure overlapping span copies in the decoder and an active-alphabet search
plus overlapping copies in the encoder. Test both random JPEGs and highly
compressible inputs with short moves. Verify empty blocks, malformed data,
multi-block streams and external decoder interoperability.

### Step 3 results

The JPEG repeat took 4.58 s for Archive reads, 4.53 s for Reader reads and
7.46 s for writes (initial baseline: 8.22, 8.04 and 9.53 s). The encoder
keeps a scalar path for alphabets of eight symbols or fewer. On seeded
1.1 MB inputs with 2, 4 and 256 symbols, five-run median encode times went
from 146/82/90 ms to 151/81/74 ms and decode times from 27/30/64 ms to
30/30/39 ms. The small-alphabet cases show little benefit and some slowdown.
All three outputs matched their previous bytes and passed `bzip2 -t`.

## 4. Investigate PPMd memory and CPU separately

Evaluate exclusive, size-matched dictionary reuse during sequential I1
decoding. Follow the [lifetime checks](allocation-roadmap.md#6-treat-ppmd-as-a-memory-lifetime-problem)
for clearing, retained memory, concurrency and failures. Separately profile
the masked-state scans in `EncodeSymbol2` and `DecodeSymbol2` and test more
compact scratch storage without changing the bitstream.
