# JPEG archive optimization results

Baseline: `4a65b21`, Apple M4, macOS ARM64, .NET 10.0.16, Release. Use the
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
decoding. Follow the [lifetime checks](allocation-guidelines.md#6-treat-ppmd-as-a-memory-lifetime-problem)
for clearing, retained memory, concurrency and failures. Separately profile
the masked-state scans in `EncodeSymbol2` and `DecodeSymbol2` and test more
compact scratch storage without changing the bitstream.

### Step 4 results

The built-in ZIP provider can keep one cleared I1 dictionary up to 16 MiB
plus allocator metadata per archive or reader. Only a disposed decoder that
reached its end marker can return an array. Encrypted entries bypass reuse.
Overlapping decoders get separate arrays. The cache closes with the volume.

| JPEG repeat | Baseline | Dictionary reuse | Reuse and compact offsets |
|---|---:|---:|---:|
| Archive allocated bytes | 369,899,056 | 17,566,416 | 17,498,832 |
| Reader allocated bytes | 369,915,464 | 17,564,584 | 17,497,000 |
| Archive elapsed | 72.00 s | 70.05 s | 49.66 s |
| Reader elapsed | 69.58 s | 70.64 s | 49.80 s |

The symbol loop now saves dictionary offsets instead of copying states
containing managed references. Writes took 43.79 s versus 43.91 s after
step 1, too close to claim a speedup. Repeat trace samples still concentrate
in `DecodeSymbol2` (70%) and `EncodeSymbol2` (66%). All 22 PPMd compressed
payloads matched their step 1 bytes.

A separate forced-GC experiment used the `PpmdI1Lifetime` inputs with a
shared cache, consumed the end marker, then closed the cache. Values are
decimal MB; retained bytes were measured after closing with the disposed
wrappers still reachable.

| Case | Allocated before → after | Peak live after | Retained after close |
|---|---:|---:|---:|
| Single | 16.81 → 16.81 | 16.85 | 0.00 |
| Eight sequential | 134.51 → 17.04 | 16.90 | 0.00 |
| Eight alternating 1/16 MiB | 71.60 → 71.58 | 16.98 | 0.07 |
| Four simultaneous | 67.40 → 67.38 | 67.45 | 0.21 |
| Sixteen simultaneous | 269.24 → 269.19 | 270.03 | 0.47 |

While open, the sequential cache retained about 16 MiB between entries.
This improves cumulative allocation for matching sizes without lowering
the peak memory required for simultaneous decodes. The standalone
`--ppmd-lifetime` command uses direct decoders without the ZIP cache.
