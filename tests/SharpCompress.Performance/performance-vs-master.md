# `performance` vs. `master`

Compared `performance` at `45266c2e` with local `master` at `841fa198`, its
merge base. Both builds used the same benchmark code and archive fixtures for
the measured cases, including the new `AsyncFileBenchmarks` cases.

For results after the decoder changes, see [current branch validation](#current-branch-validation).

## Results at `45266c2e`

The largest time gains were file-backed ZIP extraction with **LZMA (27% less
time)** and **BZip2 (27% less time)**, and BZip2 ZIP writing (**18% less time**).
In-memory ZIP extraction used **49–53% fewer managed bytes** across both APIs.
Async TAR creation used **25% fewer managed bytes** with essentially unchanged
time. The BZip2 extraction speedup did not lower its roughly 16.5 MB of
allocation per extraction on this fixture. File-backed 7z LZMA extraction was
essentially unchanged; 7z LZMA2 used 2.7% fewer managed bytes and was slightly
faster in both run orders.

All 28 distinct cases completed on both revisions. The deltas below are
`(performance / master) - 1`; negative is better. Small timing differences
should be read in the context of run-to-run variation.

### File-backed async I/O

| Workload | Master µs | Branch µs | Time Δ | Master bytes | Branch bytes | Allocation Δ |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Extract Tar.XZ | 2,849.42 | 2,906.46 | +2.0% | 245,145 | 245,790 | +0.3% |
| Extract Tar.ZStandard | 536.86 | 453.02 | -15.6% | 37,343 | 34,846 | -6.7% |
| Extract ZIP BZip2 | 12,660.77 | 9,257.00 | -26.9% | 16,535,046 | 16,525,035 | -0.1% |
| Extract ZIP Deflate | 465.24 | 365.96 | -21.3% | 37,691 | 22,733 | -39.7% |
| Extract ZIP Deflate64 | 406.06 | 369.86 | -8.9% | 894,069 | 885,255 | -1.0% |
| Extract ZIP LZMA | 14,490.13 | 10,540.46 | -27.3% | 67,916 | 49,901 | -26.5% |
| Write ZIP BZip2 | 38,341.53 | 31,459.60 | -17.9% | 5,353,159 | 5,346,503 | -0.1% |
| Write ZIP ZStandard | 501.57 | 588.20 | +17.3% | 8,959 | 8,759 | -2.2% |
| Extract 7z LZMA, sequential Reader | 9,831.51 | 9,855.55 | +0.2% | 96,215 | 95,659 | -0.6% |
| Extract 7z LZMA2, sequential Reader | 1,886.40 | 1,850.84 | -1.9% | 83,029 | 80,772 | -2.7% |

The file-backed 7z rows average two run means per revision, with the revision
order reversed for the second pair. Both solid fixtures contain the same
three files (100,926 bytes total) and use BCJ for the executable. The LZMA
fixture has one additional empty directory. The individual time deltas were
**+1.3% and -0.8%** for LZMA, and **-3.1% and -0.7%** for LZMA2.

#### Follow-ups identified at `45266c2e` (historical)

Items 1–3 were subsequently implemented. For their validation status and the
remaining work, see the [branch performance plan](performance-plan.md).

1. **ZIP BZip2 extraction: size the decoder buffers to the decoded block.**
   Each of the three entries declares `BZh9`.
   [`SetDecompressStructureSizes`](../../src/SharpCompress/Compressors/BZip2/CBZip2InputStream.cs#L1227)
   immediately allocates a 900,000-element `char[]` and `int[]` per entry,
   accounting for 16.2 MB of the measured 16.5 MB. Start `ll8` smaller and
   grow it only as needed up to the declared limit; allocate `tt` for the
   completed block's actual length. Reuse capacity across blocks. Measure
   small entries first, then check a full-size block and concatenated
   streams before deciding whether to pool the larger buffers.
2. **ZIP Deflate64 extraction: pool the inflater history window.**
   [`OutputWindow`](../../src/SharpCompress/Compressors/Deflate64/OutputWindow.cs)
   allocates 256 KiB per inflater. The three entries account
   for 768 KiB of the roughly 865 KiB still allocated. Return the window on
   disposal and preserve the initialized-history guarantees with reused
   buffers; profile dynamic Huffman table allocations after that.
3. **7z LZMA extraction: let the async range decoder use the packed-input
   boundary.** `DecoderStream` already wraps the physical packed stream in
   a bounded `BufferedSubStream`, but
   [`DecoderRegistry`](../../src/SharpCompress/Compressors/LZMA/DecoderRegistry.Async.cs#L37)
   passes `-1` to `LzmaStream`. The LZMA1 range decoder still takes the one-byte async path
   instead of the bounded refill that helped ZIP LZMA. Try giving it a
   distinct read-ahead bound for a directly packed, unencrypted stream;
   keep final consumed-length validation separate so coder chains, AES
   padding, and valid end-marker behavior retain their current semantics.
   Benchmark that on the same 7z fixture. LZMA2 already reads whole bounded
   compressed chunks on the async fast path, so profile that path separately
   before changing its buffering.
4. **ZIP BZip2 writing: target encoder scratch after batching.** The write
   time fell, but roughly 5.35 MB per operation remains. Profile the
   sort/MTF buffers allocated by
   [`EnsureSortStructures`](../../src/SharpCompress/Compressors/BZip2/CBZip2OutputStream.cs#L1870)
   before pooling them;
   compare the same block size and check output size so the benchmark
   measures allocation savings at equivalent compression settings.

### Memory-backed workloads

| Workload | Master µs | Branch µs | Time Δ | Master bytes | Branch bytes | Allocation Δ |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| GZip decompress, sync | 61.34 | 60.86 | -0.8% | 1,061 | 854 | -19.5% |
| GZip decompress, async | 60.45 | 62.41 | +3.2% | 997 | 1,056 | +5.9% |
| RAR extract, async Archive | 481.60 | 474.26 | -1.5% | 68,110 | 65,123 | -4.4% |
| RAR extract, async Reader | 478.31 | 447.28 | -6.5% | 70,174 | 67,251 | -4.2% |
| RAR5 warm header scan, encrypted headers and files | 55.01 | 55.83 | +1.5% | 15,173 | 15,378 | +1.4% |
| RAR5 warm header scan, encrypted files only | 26.02 | 24.52 | -5.8% | 6,949 | 6,762 | -2.7% |
| RAR5 warm header scan, unencrypted | 20.76 | 20.39 | -1.8% | 5,838 | 5,718 | -2.1% |
| 7z LZMA extract, async Archive | 10,949.57 | 11,622.88 | +6.1% | 84,360 | 84,595 | +0.3% |
| 7z LZMA2 extract, async Archive | 2,249.53 | 2,302.83 | +2.4% | 67,981 | 67,947 | -0.1% |
| 7z LZMA2 extract, async Reader | 2,256.75 | 2,305.00 | +2.1% | 70,757 | 70,757 | +0.0% |
| Tar create 10 small files, sync pooled | 22.77 | 22.52 | -1.1% | 22,067 | 17,261 | -21.8% |
| Tar create 10 small files, async pooled | 24.40 | 24.26 | -0.6% | 23,051 | 17,174 | -25.5% |
| Tar.GZip extract, async Reader | 512.82 | 486.57 | -5.1% | 112,525 | 107,237 | -4.7% |
| ZIP create 10 small files, async pooled | 174.10 | 168.35 | -3.3% | 86,101 | 85,856 | -0.3% |
| ZIP extract, sync Archive | 289.96 | 394.22 | +36.0% | 22,141 | 10,883 | -50.8% |
| ZIP extract, async Archive | 286.26 | 272.73 | -4.7% | 23,256 | 11,815 | -49.2% |
| ZIP extract, sync Reader | 284.01 | 269.76 | -5.0% | 22,390 | 10,718 | -52.1% |
| ZIP extract, async Reader | 282.70 | 270.96 | -4.2% | 22,825 | 10,785 | -52.7% |

### Timing recheck

Six cases were rerun in the reverse revision order (master first) with the
same job settings. The apparent **36% sync ZIP Archive slowdown did not
reproduce**. Its allocation reduction held: 22,395 to 10,859 bytes per
operation on the recheck. ZStandard timing and 7z LZMA timing changed
direction between runs; these measurements do not establish a time regression
or improvement for those cases.

| Workload | Full run time Δ | Recheck master µs | Recheck branch µs | Recheck time Δ |
| --- | ---: | ---: | ---: | ---: |
| Extract Tar.ZStandard | -15.6% | 716.88 | 778.93 | +8.7% |
| Write ZIP ZStandard | +17.3% | 1,048.11 | 716.37 | -31.7% |
| 7z LZMA extract, async Archive | +6.1% | 11,130.18 | 10,563.98 | -5.1% |
| 7z LZMA2 extract, async Archive | +2.4% | 2,265.72 | 2,303.07 | +1.6% |
| ZIP extract, sync Archive | +36.0% | 488.65 | 462.66 | -5.3% |
| ZIP extract, sync Reader | -5.0% | 276.10 | 290.40 | +5.2% |

For ZStandard, run the same codec against an in-memory source or sink as well
as a file, and count read/write calls and bytes per call. That will help
distinguish a codec or wrapper cost from filesystem timing. The sync ZIP
Archive slowdown did not reproduce, so its next check is a fixture with more
entries.

## Method

- December 5, 2026: Apple M4 (arm64), macOS 27.2.1, .NET SDK 10.0.403,
  runtime 10.0.14, BenchmarkDotNet 0.15.8, Release builds.
- Sequential runs using the project's in-process job: 5 warmup iterations,
  30 measurement iterations, 30 invocations per iteration. BenchmarkDotNet
  ran at normal process priority. The full run measured `performance` first.
- File-backed cases use asynchronous `FileStream` handles on a warm filesystem.
  ZIP writes include closing a temporary output file and use a fixed 256 KiB
  random payload. The other cases use the existing in-memory inputs and outputs.
  These workloads include the archive open, processing, and disposal costs.
- Times are BenchmarkDotNet means. Allocation numbers are managed bytes per
  operation; they do not measure peak memory or native allocations.

## Reproduce

Run this from each revision with identical benchmark sources. Copy
`Benchmarks/AsyncFileBenchmarks.cs`, `Benchmarks/ArchiveBenchmarkBase.cs`, and
`Benchmarks/TarBenchmarks.cs` into the benchmark project in a detached `master`
worktree. The updated fixture lookup works from either checkout, and the
Tar.GZip workload uses the Reader API for compressed TAR.

```sh
dotnet run --project tests/SharpCompress.Performance -c Release -- \
  --filter '*AsyncFileBenchmarks.ExtractZipAsync*' \
    '*AsyncFileBenchmarks.ExtractTarAsync*' '*AsyncFileBenchmarks.WriteZipAsync*' \
    '*ZipBenchmarks.ZipExtract*' '*ZipBenchmarks.ZipCreateSmallFilesAsyncPooled*' \
    '*TarBenchmarks.TarCreateSmallFiles*Pooled*' '*TarBenchmarks.TarGzipExtractAsync*' \
    '*RarBenchmarks.RarExtract*Async*' '*RarEncryptedBenchmarks.HeadersWarmAsync*' \
    '*SevenZipBenchmarks.SevenZipLzma*ExtractAsync*' '*GZipBenchmarks.GZipDecompress*' \
  --join --exporters JSON --artifacts ./benchmark-results
```

For the two file-backed 7z cases:

```sh
dotnet run --project tests/SharpCompress.Performance -c Release -- \
  --filter '*AsyncFileBenchmarks.ExtractSevenZipAsync*' \
  --join --exporters JSON --artifacts ./benchmark-results-7z
```

## Current branch validation

December 7, 2026, same host, runtime, Release job, fixtures and 28 filters as
above. Both revisions ran the same benchmark sources. The first pair ran
`bbe9e6a4` (merge base), then `b8479ac` (detector fix); some supplementary
probes and builds overlapped this pair. The second pair ran `e0fe4ee0`
(BZip2 buffer correction), then the merge base, without competing validation
jobs. The first delta is included to show run-order sensitivity; both time
columns and both byte columns are **second-pair** means per operation.

| Workload | First time Δ | Base µs | Final µs | Final time Δ | Base B | Final B |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| File: extract ZIP BZip2 | −13.0% | 10,815 | 7,190 | −33.5% | 16,536,367 | 851,671 |
| File: extract ZIP Deflate | −4.8% | 331 | 315 | −4.8% | 38,486 | 21,145 |
| File: extract ZIP Deflate64 | −12.5% | 358 | 314 | −12.2% | 894,882 | 97,083 |
| File: extract ZIP LZMA | −84.2% | 13,162 | 1,970 | −85.0% | 68,532 | 23,440 |
| File: extract 7z LZMA, sequential | −42.6% | 10,126 | 6,150 | −39.3% | 96,173 | 81,933 |
| File: extract 7z LZMA2, sequential | −11.3% | 2,000 | 2,113 | +5.6% | 83,062 | 66,683 |
| File: extract Tar.XZ | +99.5% | 2,637 | 2,354 | −10.7% | 251,156 | 247,175 |
| File: extract Tar.ZStandard | +211.4% | 353 | 227 | −35.6% | 37,318 | 34,145 |
| File: write ZIP BZip2 | −14.2% | 34,990 | 29,244 | −16.4% | 5,354,462 | 5,348,058 |
| File: write ZIP ZStandard | +40.2% | 444 | 447 | +0.9% | 9,103 | 8,559 |
| GZip decompress, sync | −0.5% | 57.12 | 57.02 | −0.2% | 1,074 | 1,011 |
| GZip decompress, async | +0.7% | 58.62 | 57.30 | −2.3% | 1,195 | 1,112 |
| RAR extract, async Archive | +5.7% | 519 | 508 | −2.2% | 68,378 | 65,146 |
| RAR extract, async Reader | −2.8% | 402 | 393 | −2.2% | 70,218 | 67,274 |
| RAR5 warm scan, encrypted headers and files | −1.8% | 48.65 | 50.29 | +3.4% | 15,375 | 15,401 |
| RAR5 warm scan, encrypted files only | +0.1% | 23.34 | 22.73 | −2.6% | 6,994 | 6,874 |
| RAR5 warm scan, unencrypted | +3.5% | 19.63 | 19.55 | −0.4% | 6,106 | 5,986 |
| 7z LZMA extract, async Archive | −80.8% | 10,041 | 1,990 | −80.2% | 84,576 | 55,763 |
| 7z LZMA2 extract, async Archive | −5.8% | 2,029 | 2,013 | −0.8% | 67,954 | 55,683 |
| 7z LZMA2 extract, async sequential | −6.9% | 2,037 | 1,959 | −3.8% | 70,698 | 57,883 |
| TAR create small files, sync pooled | −1.7% | 20.93 | 21.30 | +1.8% | 22,099 | 17,283 |
| TAR create small files, async pooled | +0.5% | 22.71 | 23.29 | +2.6% | 23,083 | 17,219 |
| Tar.GZip extract, async Reader | −5.3% | 454 | 433 | −4.5% | 112,413 | 107,069 |
| ZIP create small files, async pooled | −5.0% | 92.21 | 169.77 | +84.1% | 86,123 | 86,123 |
| ZIP extract, sync Archive | +0.2% | 254 | 249 | −2.1% | 22,835 | 10,915 |
| ZIP extract, async Archive | −2.7% | 258 | 248 | −3.6% | 24,235 | 12,099 |
| ZIP extract, sync Reader | −3.5% | 255 | 246 | −3.8% | 23,276 | 10,740 |
| ZIP extract, async Reader | −1.8% | 258 | 250 | −3.1% | 23,900 | 11,052 |

**Small-file write recheck:** ran just the three pooled ZIP/TAR creation
cases in base/final/final/base order. ZIP measured 289.56 / 280.35 / 280.22 /
284.60 µs respectively: the apparent 84% slowdown did not repeat. Async TAR
measured 27.97 / 27.68 / 27.24 / 27.61 µs. Neither warrants a writer change.
Tar.XZ and ZStandard file timings were also unstable across the full runs.

**BZip2:** before the correction, file-backed ZIP extraction allocated
1,094,264 B/op. The final implementation reduced this to 851,671 B/op and
also recovered the full-block allocation regression. The [branch plan](performance-plan.md)
records that control and the many-entry, cold/warm, and suspending-I/O checks.
