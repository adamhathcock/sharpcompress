# Parallel ZIP extraction results

This change is for the release after 0.51. See the [plan](../../docs/parallel-extraction.md).

**Decision:** retain as opt-in. Sync extraction is 2 to 8 times faster for all but the
smallest archive, with up to twice the processor time.

## Measurements

Windows 11 x64, Intel Core Ultra 7 155H (22 logical processors), SDK 10.0.405, .NET 10, Release.

`WriteToDirectory` to the system drive. The
archives hold C# source mixed with 25% random data. Each value is the median of 2 to
40 extractions in one process after a warm-up, with default tiering and the input
file cached. This is less strict than the [method of the 0.51 review](optimization-review.md#method), so use the
ratios as a guide only.

| Archive | Sequential | Parallel | Parallel async | Processor time, sequential / parallel | Peak working set, sequential / parallel |
| --- | ---: | ---: | ---: | ---: | ---: |
| 2,000 files of 4 KB, Deflate | 1,636 ms | 822 ms | 884 ms | 1,755 / 3,469 ms | 55 / 65 MiB |
| 5 files of 1 KB, Deflate | 4.7 ms | 3.9 ms | 4.1 ms | 4 / 12 ms | 32 / 35 MiB |
| 8 files of 32 MiB, Deflate | 1,575 ms | 240 ms | 278 ms | 1,625 / 1,719 ms | 41 / 56 MiB |
| 8 files of 32 MiB, stored | 367 ms | 111 ms | 133 ms | 422 / 490 ms | 35 / 38 MiB |
| 16 files of 4 MiB, LZMA | 1,163 ms | 138 ms | 341 ms | 1,242 / 1,885 ms | 43 / 82 MiB |
| `Zip.many.aes256.datadescriptor.zip` | 74 ms | 37 ms | 36 ms | 84 / 168 ms | 38 / 47 MiB |

- The smallest archive is not slower, so there is no minimum size.
- For 2,000 small files, about 300 ms of the 822 ms is the first pass, which checks
  paths and creates directories on one thread. The workers repeat these checks.
  Separating the path calculation from the file system checks could remove most of it.
- Async LZMA decoding used more than twice the time of sync decoding before this change
  as well.
- 7z LZMA2 decoding now shares the positional input stream. Its time did not change:
  medians of 101 and 132 ms before, 106 and 111 ms after.

## Pooled input buffers

The table above was measured before the input buffers were pooled. This table compares
parallel extraction before and after that change, on the same machine. Each time is the
range of the medians of 2 runs, or 6 runs for small files with async.

| Archive | Time before | Time after | Allocated before | Allocated after |
| --- | ---: | ---: | ---: | ---: |
| 2,000 files of 4 KB, Deflate | 909–970 ms | 937–978 ms | 25.4 MiB | 16.6 MiB |
| 2,000 files of 4 KB, Deflate, async | 908–1,099 ms | 913–1,062 ms | 29.2 MiB | 20.4 MiB |
| 8 files of 32 MiB, Deflate | 248–254 ms | 240–249 ms | 0.6 MiB | 0.1 MiB |
| 8 files of 32 MiB, stored | 115–117 ms | 99 ms | 0.6 MiB | 0.1 MiB |
| 16 files of 4 MiB, LZMA | 166–168 ms | 136–137 ms | 1.2–1.7 MiB | 0.2 MiB |
| 16 files of 4 MiB, LZMA, async | 336–342 ms | 341–349 ms | 3.8–4.2 MiB | 2.2–2.9 MiB |

## Async 7z LZMA2

The async 7z methods now decode the blocks of an LZMA2 folder in parallel, as the sync methods
do. `WriteToDirectory` and `WriteToDirectoryAsync`, medians of 3 to 6 runs, on the same machine:

| Archive | Sequential | Parallel | Sequential async | Parallel async |
| --- | ---: | ---: | ---: | ---: |
| One file of 128 MiB | 2,244 ms | 452–570 ms | 2,292–2,329 ms | 486–743 ms |
| One file of 32 MiB | 613 ms | 137 ms | 596 ms | 186 ms |
| 200 files of 256 KiB, one folder each | 1,204 ms | 1,206 ms | 1,170 ms | 1,201 ms |

- Before this change, async took 2,361 ms for the 128 MiB file with parallelism on or off.
- Small folders have one block, so they are decoded in sequence.
- Parallel decoding of the 128 MiB file uses 1.3 to 3.3 times the processor time, and a peak
  working set of 112 to 121 MiB instead of 40 to 46 MiB.

## 7z folders

`WriteToDirectory` and `WriteToDirectoryAsync` with parallelism enabled, before and after folders
were extracted in parallel. Times are medians of 3 to 7 runs. A range shows separate sets of runs.
Same machine, 22 logical processors:

| Archive | Before | After | Before, async | After, async | Peak working set |
| --- | ---: | ---: | ---: | ---: | ---: |
| 200 files of 256 KiB, LZMA2, one folder each | 1,235 ms | 198–220 ms | 1,170 ms | 238–290 ms | 45 / 67 MiB |
| 8 files of 32 MiB, LZMA, one folder each | 3,112 ms | 509–574 ms | 7,602 ms | 1,503–1,574 ms | 103 / 623 MiB |
| 8 files of 32 MiB, LZMA2, one folder each | 995 ms | 559–765 ms | 1,223 ms | 569–849 ms | 135 / 136 MiB |
| One file of 128 MiB, LZMA2, one folder | 384 ms | 409–435 ms | 548–674 ms | 450–956 ms | 112 / 114 MiB |

- The archive with one folder does not use this path. In alternating runs its async medians were
  548 to 641 ms before and 545 to 622 ms after.
- Each open folder needs its own LZMA window. The windows are pooled, but folders that are open at
  the same time cannot share one. The total window size is limited to 512 MiB. For 24 folders of
  64 MiB with 64 MiB dictionaries this reduced the peak working set from 2,863 to 1,324 MiB, and
  the time changed from 363 to 392 ms. Sequential extraction took 2,017 ms and 167 MiB.
- The peak is higher than the limit because a window grows by doubling, and the smaller buffers
  stay in the pool.

## Async LZMA with bounded input larger than 64 KiB

Apple M4, 10 cores, macOS 27.3, SDK 10.0.405, .NET 10.0.16, Release, default
tiering. Baseline `f54cae1e` versus reusing the fast decoder between async
refills. Parallelism remains opt-in. These measurements use recreated archives
and are separate from the Windows results above.

| Archive | Sequential async before / after | Parallel async before / after | Parallel sync before / after |
| --- | ---: | ---: | ---: |
| ZIP LZMA, 16 × 4 MiB | 1,713 / 800 ms | 310 / 147 ms | 167 / 140 ms |
| 7z LZMA, 8 × 32 MiB, one folder each | 5,833 / 2,657 ms | 1,021 / 539 ms | 440 / 441 ms |
| 7z LZMA2, one 32 MiB file | 403 / 412 ms | 151 / 165 ms | 114 / 111 ms |

A temporary harness timed archive open, extraction to disk and disposal.
Each median covers six extractions in two fresh processes with reversed order.
Warm-ups checked filenames and SHA-256 hashes against the source files. 7-Zip
26.01 compressed C# source mixed with 25% random bytes. A second comparison
with 12 samples per build measured parallel async 7z LZMA at 1,005 / 475 ms
and LZMA2 at 143 / 138 ms. The LZMA2 difference changed direction. The sync
decoder was unchanged.

Keep the existing pooled `ValueTask` builders. In a separate 4 MiB raw LZMA
probe with 4 KiB reads, inline completion allocated 624 bytes with either
builder on the new path. With a yield on each read, typical warm allocations
were about 44–52 KiB with pooling and 154–170 KiB without it, with occasional
large outliers. Adding pooling to the output window methods showed no
consistent benefit on the baseline. The decoder still requests at most
64 KiB of compressed input storage at a time.
