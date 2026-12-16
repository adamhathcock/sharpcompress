# Fresh-session plan: SharpCompress allocation work

**Start with step 16a, TAR BZip2 probe reuse.** Step 15 was profiling only.
The strongest evidence is duplicate decoder creation, not a need for a new
pool. Do one codec per commit and measure each independently.

## Paste into a new session

> Read `AGENTS.md`, `tests/SharpCompress.Performance/allocation-plan-next.md`
> and `allocation-results-15.md` in that directory. Implement **16a only**.
> Establish a fresh baseline first, add a decoder-count regression test,
> reuse the bounded successful BZip2 TAR probe if compatible, and compare
> before/after with the controls below. Preserve public APIs, fallback and
> stream ownership. Record measurements and rejected ideas in the performance
> Markdown, check off only completed items, and commit validated code/tests
> separately from results. Do not push. If the experiment fails its gate,
> remove only your experimental changes and document why.

## Starting point

- Branch at handoff: `adam/allocation-roadmap`. Check `git status -sb`
  and `git log -5 --oneline` before editing. No temporary driver,
  saved binaries or external worktree is needed.
- [Roadmap](allocation-roadmap.md): steps 0–11 and 15 complete. Steps 12–14
  (Shrink, async legacy ZIP, large ZIP metadata) are proposals, not missing
  prerequisites. [Step 15 results](allocation-results-15.md) contain all
  fixtures, setup, allocation stacks and controls. Benchmark commit `84de186e`.
- Use the local format skills when applicable. Keep existing sync/async
  behavior, including cancellation, disposal and caller-owned streams.

## Implementation queue

### 16. Avoid duplicate compressed TAR startup

- [ ] **16a — BZip2 first.** `Tar.tar.bz2` started two decoders and allocated
  about 1.4 MiB per sequential extraction in both APIs. Target one decoder
  for an ordinary first header. Do not assume allocation will halve.
- [ ] **16b — LZW separately.** `Tar.tar.Z` started two decoders and allocated
  817/822 KiB sync/async. Verify `LzwStream` ownership and header initialization
  independently. If only one codec passes the gate, keep only that one.

1. Read `src/SharpCompress/Factories/TarFactory.cs` (`PrepareProbeStream`,
   `RecordHeader`, `CompleteProbe`, sync/async open), `Readers/Tar/TarReader.cs`,
   `Services/ReaderService.cs` and [the Zstandard precedent](allocation-results-7.md).
   Compare probe and extraction provider calls, options and disposal. BZip2
   can decode a whole block just to produce a TAR header.
2. In `tests/SharpCompress.Test/Streams/TarLifetimeTests.cs`, adapt the
   counting provider pattern to delegate to the real default provider for
   both sync and async. Count opens through extraction, compare file names,
   order, sizes and hashes, and verify first-header probe success versus
   reopen for GNU long names or PAX exceeding the replay limit. Cover
   correct, missing and wrong hints and seekable/forward-only input.
3. If equivalent, extend the **existing** one-block decoded replay to the
   exact eligible decoder and matching compression type. Keep the 512-byte
   bound, leave read-ahead in the live decoder, and preserve fallback for
   custom providers and longer probes. GZip has special probe semantics.
   Do not change ZIP precedence, compressed rewind capacity or factory order.
4. Exercise early disposal before the first entry, `LeaveStreamOpen` both
   ways, cancellation, truncated/corrupt data, failure during probe disposal,
   existing recording sessions and a large non-seekable block. Confirm pooled
   BZip2 state is returned on every path. Include `Tar.tar.zst`, plain TAR,
   GZip and the other candidate as controls. Record bytes read and decoder
   starts outside timed runs. Stop if correctness requires unbounded replay.

### 17–20. Ranked follow-ups, each requiring its own baseline

- [ ] **17 — 7Zip PPMd H rescaling.** Inspect `Compressors/PPMd/H/PpmContext.cs`
  `Rescale`, `State` and `StateRef`. Measure local scratch reuse or moving
  temporaries out of the insertion loop. Preserve heap offsets, aliasing and
  update order. Check 7Zip PPMd, RAR PPMd, parallel decoders and corrupt data.
  Do not revive the rejected ZIP I1 dictionary paging experiment.
- [ ] **18 — RAR5 decode table initialization.** Count `UnpackBlockTables.Init`
  calls per file under `Compressors/Rar/UnpackV2017`. Compare stored, solid,
  non-solid and split inputs. Test decoder-local reset versus reallocation;
  preserve solid history and clear stale quick-lookup entries on non-solid
  restart. Independently measure lazy PPMd H creation in `UnpackV1` for
  stored and non-PPMd RAR. Never share mutable decoder state across readers.
- [ ] **19 — 7Zip async filters and LZMA.** Attribute CPU separately from
  allocation. Compare `7Zip.LZMA.7z`, LZMA2, Copy, ZIP LZMA and TAR LZip.
  Trace `Compressors/Filters/Filter.Async.cs` slices copied to arrays;
  validate BCJ tail handling, offsets, short reads, non-array memory and
  genuinely suspended I/O. Don't assume copies explain the timing gap.
- [ ] **20 — BZip2 and pooled-buffer follow-up.** Reprofile after 16a.
  Compare ZIP/7Zip BZip2 and direct multi-block streams. Inspect symbol-buffer
  growth and the two `char[]` selector arrays. For 7Zip Zstandard and TAR
  XZ/LZip, measure pool misses and retained capacity before changing rentals.
  See [previous BZip2 work](performance-plan.md#bzip2-decoder-block-index-pooling).

## Commands and acceptance gates

Run at the repository root. Use the same SDK, configuration, tiering and job
on both sides. Save logs outside the repo. The first command includes both
TAR candidates and controls; omit `--scaling` for longer confirmation runs.

```sh
DOTNET_TieredCompilation=0 dotnet run -c Release --project tests/SharpCompress.Performance -- \
  --scaling --filter '*CrossFormatBenchmarks*Tar.tar*'
dotnet test tests/SharpCompress.Test -c Release -f net10.0 -- \
  --filter-class '*TarLifetimeTests' '*TarReader*' '*ReaderFactory*' '*BZip2*' '*Lzw*'
dotnet csharpier format .
dotnet build src/SharpCompress -c Release
dotnet test tests/SharpCompress.Test -c Release -f net10.0
dotnet build tests/SharpCompress.Test -c Release -f net48
dotnet csharpier check .
git diff --check
```

Use fresh processes in both orders. Require at least 10% lower allocation,
5% higher throughput or a demonstrated scaling/peak-memory benefit. Investigate
repeatable control slowdowns over 3%. Record per-case means, allocations,
retention costs, validation and commit IDs in `allocation-results-16.md`.
Run net48 tests on Windows. Update this checklist and the main roadmap.
