# Step 15: cross-format allocation profile

**Start with [the next-session plan](allocation-plan-next.md).** These are
baselines, not before/after improvements. Library `a9e4731d`, benchmark
`84de186e`, macOS ARM64, SDK 10.0.403, .NET 10.0.14, Release. No library
changes in this step.

## Reproduce

From the repository root, run twice in separate processes:

```sh
DOTNET_TieredCompilation=0 dotnet run -c Release --project tests/SharpCompress.Performance -- \
  --scaling --filter '*CrossFormat*'
```

[CrossFormatBenchmarks](Benchmarks/CrossFormatBenchmarks.cs) uses fixture
bytes loaded once, a new seekable memory stream per operation, no extension
hint, and `Stream.Null` for output. Includes open, extraction and disposal.
7Zip uses `SevenZipArchive` and `ExtractAllEntries`; the others use
`ReaderFactory`. Async uses the corresponding async APIs. Setup verifies the
same ordered file names and SHA-256 digests between sync and async, then
compares the three payload hashes with `tests/TestArchives/Original`
(100,926 bytes total). Both runs completed 44 extraction and 16 scan cases.

BenchmarkDotNet in-process, three warmups, seven measured iterations with
one invocation each. Table shows first-run managed KiB per operation and
the range of the two mean times in µs. Extraction allocations repeated
within 1 KiB except 7Zip PPMd (up to 5.9 KiB difference) and async ZIP BZip2
(1.3 KiB). Small differences are noisy. This measures neither retained
memory nor cold pool cost. Memory-backed async times do not predict file I/O.

| Fixture | Sync KiB | Async KiB | Sync µs | Async µs |
| --- | ---: | ---: | ---: | ---: |
| 7Zip.Copy.7z | 14.0 | 15.1 | 17–18 | 25–35 |
| 7Zip.LZMA.7z | 17.2 | 78.5 | 2,610–2,615 | 9,191–9,293 |
| 7Zip.LZMA2.7z | 16.7 | 62.4 | 2,604–2,654 | 2,601–2,653 |
| 7Zip.BZip2.7z | 367.7 | 418.9 | 3,734–3,825 | 9,268–9,341 |
| 7Zip.PPMd.7z | 1,244.8 | 1,296.1 | 40,037–40,210 | 68,377–69,159 |
| 7Zip.ZSTD.7z | 272.3 | 317.7 | 100–103 | 103 |
| Rar.none.rar | 62.8 | 65.8 | 61 | 88–89 |
| Rar.rar | 68.2 | 72.2 | 479–514 | 500–576 |
| Rar.solid.rar | 66.0 | 70.0 | 472–482 | 492–506 |
| Rar5.none.rar | 41.6 | 46.3 | 59–62 | 92–93 |
| Rar5.rar | 100.7 | 105.4 | 608–623 | 659–670 |
| Rar5.solid.rar | 61.4 | 65.8 | 600–628 | 652–657 |
| Tar.tar | 23.5 | 23.5 | 20 | 42 |
| Tar.tar.gz | 109.3 | 111.1 | 490–526 | 509 |
| Tar.tar.bz2 | 1,407.2 | 1,410.4 | 8,644–8,792 | 18,566–18,783 |
| Tar.tar.xz | 236.6 | 237.6 | 2,833–2,842 | 2,854 |
| Tar.tar.lz | 235.3 | 204.4 | 3,120–3,157 | 16,647–16,749 |
| Tar.tar.Z | 816.8 | 822.2 | 459–505 | 505–518 |
| Tar.tar.zst | 29.7 | 30.8 | 89–94 | 113–119 |
| Zip.deflate.zip | 15.5 | 15.8 | 330–337 | 313–361 |
| Zip.bzip2.zip | 486.3 | 487.7 | 3,941–3,951 | 11,398–11,663 |
| Zip.lzma.zip | 16.4 | 17.0 | 2,598–2,800 | 2,606–2,650 |

**Scan control:** `ArchiveFactory.OpenArchive` and sum entry key lengths
without opening payloads. Across both runs: 7Zip 18.5–20.0 KiB, RAR 20.6,
RAR5 19.5, plain TAR 28.3, ZIP 12.8–15.0. Compressed TAR is reader-only.
These are different API paths; don't subtract scan bytes from extraction.
The small fixtures don't settle step 14's many-entry question.

**Longer check:** omit `--scaling` for five warmups and 30 iterations of 30
invocations. TAR BZip2 remained at 1,403/1,406 KiB sync/async; RAR5 non-solid
94/99 versus solid 55/60. 7Zip LZMA took 2.58/9.38 ms versus LZMA2
2.58/2.59 ms. 7Zip Zstandard remained at 267/312 KiB. Use the same job for
both sides of any comparison.

## Where the allocations occurred

Separate diagnostic passes used a temporary .NET 10 driver calling the
benchmark's `Setup`, four warmups, then 32 `Sequential` or `SequentialAsync`
calls under EventPipe (`Microsoft-Windows-DotNETRuntime`, GC keyword `0x1`,
Verbose, rundown enabled). Group `GCAllocationTick` events by type, object
size and first SharpCompress stack frames. Ticks sample allocations, including
pool misses; they do not give exact per-site totals. The counts below are
observations from those runs, not guarantees.

- **TAR:** a separate forwarding provider counted decompressor creations
  through `ReaderFactory` with the default options and no hint. Both APIs
  started BZip2 twice, LZW twice and Zstandard once; all produced 100,926
  bytes. TAR BZip2 showed 64 roughly 256 KiB byte-array ticks in
  `CBZip2InputStream.GetAndMoveToFrontDecode` per 32 extractions, plus
  `BuildBlockIndex` pool misses. TAR `.Z` showed 64 roughly 256 KiB
  `int[]` ticks in `LzwStream.ParseHeader`. The latter allocates a prefix
  table, suffix table and stack per decoder. Compare [step 7](allocation-results-7.md).
- **7Zip PPMd:** repeated 32-byte `State` and `StateRef` objects in
  `Compressors/PPMd/H/PpmContext.cs` → `Rescale`, including insertion-sort
  temporaries. This is the H model, distinct from [ZIP I1](allocation-results-6.md).
- **RAR:** even `Rar.none.rar` reached `UnpackV1.Unpack` → `ModelPpm.InitBlock`
  and allocated `See2Context` objects. RAR5 non-solid samples point to
  `UnpInitData` → `UnpackBlockTables.Init` → `DecodeTable` arrays. `Init`
  constructs five tables. Confirm exact initialization counts before reuse.
- **Other leads:** async 7Zip LZMA sampled 45,080-byte arrays in
  `Filters/Filter.Async.cs` (`ToArray`); this explains copies, not the full
  CPU gap. 7Zip Zstandard sampled 128 KiB arrays in `PooledMemoryStream` and
  `AbstractReader.Write`. TAR XZ/LZip sampled `OutWindow.EnsureCapacity`
  and 128 KiB rentals in skip paths. Separate copies, pool churn and CPU
  time before changing any of these.
- **Detection:** first-chance exception logging on successful sync extraction
  showed a ZIP-header miss for RAR and TAR, plus a RAR-signature miss for
  TAR. These were caught by detection. Don't bypass embedded ZIP search
  or reorder factories to improve a microbenchmark.
