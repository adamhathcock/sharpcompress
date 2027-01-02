# Parallel extraction of non-solid entries, ZIP first

**Goal:** `WriteToDirectory` and `WriteToDirectoryAsync` extract ZIP entries concurrently when `ReaderOptions.EnableParallelism` is on. Default behaviour does not change.

**What 7z does today:** `Lzma2ParallelDecoder` gives each worker positional reads (`RandomAccess`) on one file handle, and falls back to sequential for any other input. ZIP can reuse this. The blocker is that all ZIP entries share one stream position.

**Release:** after 0.51. Do not merge this branch before 0.51 ships.

**Status:** stages 0 to 4 are complete. See the [results](../tests/SharpCompress.Performance/parallel-zip-results.md).
In stage 5, 7z folders are complete. The other formats need a decision.

## Stages (one commit or PR each)
0. **Branch.** Create `perf/parallel-entry-extraction` from `perf/optimization-review`. Commit this plan as `docs/parallel-extraction.md` and link it from `docs/roadmap.md`.
1. **Shared positional input, no behaviour change.** Move `RandomAccessBlockStream` out of `Lzma2ParallelDecoder` and `TryGetPositionallyEquivalentInputFile` out of `ArchiveDatabase` into `IO/`. Add seek and async reads. 7z uses the moved code.
2. **Independent ZIP entries.** With parallelism on and a single-file archive, `SeekableZipFilePart` opens its own positional stream for each open. The stream rents its buffer from the shared pool, with a size that suits the entry, and does not use it for large reads. Not every decoder disposes its input, so the entry stream disposes the decoder and then the input. Cover both `LoadEntries` and `LoadEntriesAsync`.
   - Add `internal virtual bool CanOpenConcurrently => false` to `Entry`; `ZipEntry` overrides it. `ArchiveInformation.SupportsParallelExtraction` is the public way to ask.
3. **Parallel extraction** in `Services/ArchiveExtractor` (sync and async), up to `min(ProcessorCount, 32)` workers, as 7z does.
   - First pass, in order on the calling thread: list entries, check paths, create directories. Workers then write files and repeat the link checks.
   - Go sequential if any file entry cannot open concurrently, two entries share a destination (ignoring case), or there are fewer than two files.
   - Make `ExtractionBudget` thread-safe so `MaxTotalBytes` still holds across workers. Report progress under a lock, in completion order.
   - On failure, start no new entries and rethrow the original exception of the earliest failed entry, not `AggregateException`. Later entries may already be on disk.
4. **Measure and document.** Benchmark many small files, a few large files, stored data and WinZip AES: time, CPU, peak memory. Add a minimum-size threshold only if small archives get slower. Update `API.md`, `USAGE.md`, `PERFORMANCE.md` and the `EnableParallelism` comment.
5. **Other formats, each its own decision after stage 4.** Non-solid RAR needs an unpacker per worker (today one per archive). 7z runs one reader for each folder, with the total size of the open windows limited to 512 MiB. Plain TAR is mostly disk copying, so probably not worth it.

## Tests
- Same output as sequential, sync and async, for every ZIP codec fixture, encrypted, data descriptor and Zip64 archives.
- Fallbacks: memory stream, split ZIP, modified archive, duplicate and case-only-different names.
- Corrupt entry, cancellation, both byte limits, path traversal, and `LeaveStreamOpen`. Existing 7z parallel tests stay green.

## Limits
- .NET 8 and 10 only, like 7z; older targets, split archives and non-file streams stay sequential. The forward-only Reader API is unchanged.
- Memory grows with workers (PPMd and LZMA dictionaries). Custom compression providers must be thread-safe when the option is on.

## Decisions
- `EnableParallelism` turns this on. There is no worker-count setting.
- Opening several ZIP entry streams at once is tested, but not documented as supported.
- Split ZIPs and in-memory archives are not in the first version.
