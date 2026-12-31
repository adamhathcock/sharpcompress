# Optimization review for 0.51

This page records the decision for each area of the
[optimization review](../../docs/roadmap.md#optimization-review) and the
Windows x64 measurements behind it. Earlier results were mostly from macOS ARM64.

## Decisions

| Area | Decision | Reason |
| --- | --- | --- |
| LZMA async input and encoder reuse | Retain | ZIP LZMA async reads take 84% less time. [Encoder reuse](sevenzip-writer-results.md) saves 59% of allocations for small files. |
| LZMA2 writer scratch reuse | Simplified | Removing it changed nothing measurable. It was removed with the [LZMA2 storage fix](#lzma2-writer-stored-compressible-data). |
| 7z folder reuse, metadata and entry offsets | Retain | Reading 6,000 entries from one solid folder takes 62% less time. |
| 7z LZMA2 window reuse | Retain | It saves 6% of allocations, below the 10% target, for a few lines of code. No time change was reliable. |
| 7z entry CRC check | Retain, on by default | It costs about 2% for compressed data. |
| Parallel 7z LZMA2 decoding | Retain as opt-in | 2.7 to 5.1 times faster, with high memory and disk use. |
| ZIP PPMd dictionary cache | Retain, investigate small entries | 87% fewer allocated bytes, but 24–27% more time for 4 KB entries. |
| ZIP batching and descriptors | Retain | Covered by the [completed studies](allocation-guidelines.md#completed-studies). Not measured again. |
| RAR partial reads | Retain | A 64-byte read takes 75% less time. Full reads are not slower. |
| RAR quick decode tables | Retain | 10–15% faster on two mixed archives. The adaptive version has no slow case here. Tables add about 7 KB per decoder. |
| TAR probes, alignment and trailer buffer | Retain | A one-file `tar.gz` read allocates 57% less. |
| USTAR paths, 7z names, ARJ headers | Retain | USTAR writing takes 12% less time and 7z listing 30% less. |
| Shared single-byte reads | Retain | Up to 99% fewer allocated bytes. See the [ZIP exception](#checked-zip-reads-by-readbyte). |
| Directory traversal | Retain | `WriteAll` over 400 directories takes 68% less time. |
| Pooled async builders | Retain where reads suspend | 4–40% fewer allocated bytes with suspended reads, none without. No reliable time change. |
| Generated sync methods | Retain | They remove duplicate code and are not an optimization. The [remaining batches](../../docs/SYNC_METHOD_GENERATION.md#remaining-batches) are maintenance work. |
| CRC-32, BZip2 and BCJ searches | Retain | Covered by the [JPEG](image-optimization-results.md) and [decoder](decoder-results.md) results. Not measured again. |

## Method

Windows 11 x64, Intel Core Ultra 7 155H, SDK 10.0.405, .NET 10, Release. A
temporary probe was compiled against each revision and ran on the performance
cores only. Inputs were in memory unless stated. Each comparison used six fresh
processes in the order A, B, B, A, A, B. Times are medians of process medians.

All results use `DOTNET_TieredCompilation=0` unless stated. With default
tiering, unchanged controls moved by up to 11%, and two apparent slowdowns above
40% did not repeat. With tiering off, most ranges were within 10%. Treat time changes below 10% as unproven.

## Before and after each change

| Change | Workload | Time in ms | Allocated bytes |
| --- | --- | ---: | ---: |
| #1525 | ZIP LZMA, async read | 18.2 → 2.98 | 42,308 → 12,101 |
| #1525 | ZIP BZip2, async read | 18.5 → 12.3 | 16,512,232 → 495,390 |
| #1525 | 7z LZMA, async read | 22.5 → 11.9 | 96,860 → 83,710 |
| #1525 | 7z LZMA2, 200 folders | no reliable change | 550,781 → 255,157 |
| #1525 | 7z LZMA2, write 100 small files | no reliable change | 6,662,392 → 3,109,520 |
| #1546 | RAR5, first 64 bytes | 2.02 → 0.50 | 52,880 → 32,912 |
| #1546 | RAR4, first 64 bytes | 2.73 → 0.69 | 54,352 → 54,368 |
| #1546 | RAR4 and RAR5, full read | no reliable change | RAR5 52,880 → 33,024 |
| #1547, #1552 | `Rar4.mixed.normal.rar` | 7.48 → 6.70 | 89,296 → 96,152 |
| #1547, #1552 | `Rar.Audio_program.rar` | 23.0 → 19.4 | 207,568 → 214,376 |
| #1547, #1552 | `Rar20.large_entry.rar` | no reliable change | 54,320 → 61,104 |
| #1571 | ZIP PPMd, eight 4 KB entries | 13.4 → 16.6 | 134,510,050 → 17,041,108 |
| `b46e8e43` | Same, with data descriptors | 11.6 → 14.7 | 134,485,552 → 17,040,352 |
| #1605 | USTAR, write 100 deep paths | 0.162 → 0.143 | 414,340 → 392,740 |
| #1605 | 7z, list 512 long names | 0.786 → 0.549 | 417,690 → 417,689 |
| #1665 | 7z, 6,000 entries in one folder | 16.9 → 6.42 | 2,792,112 → 2,798,526 |
| #1665 | `WriteAll`, 400 directories | 33.0 → 10.5 | 743,744 → 303,960 |
| #1665 | Stored ZIP, 1 MiB by `ReadByte` | 25.0 → 20.4 | 33,557,416 → 2,652 |
| #1665 | One-file `tar.gz` | no reliable change | 28,816 → 12,408 |
| #1666 | 7z PPMd by `ReadByte` | no reliable change | 3,569,344 → 339,856 |
| #1666 | RAR5 by `ReadByte` | no reliable change | 3,268,553 → 38,802 |

## One optimization removed at a time

These compare the merge of `d9bedaba` and `203e4760` with a copy that lacks one
optimization.

**LZMA2 writer scratch reuse.** Keeping the trial decoder and output buffer
between chunks saved at most 1,800 bytes of 1.07 MB when writing 8 MiB, and no
time. The buffers already come from shared pools, and each entry has its own stream.

**LZMA2 window reuse.** Reading 200 single-entry folders allocated 274,986 bytes
with reuse and 292,498 without.

**Pooled async builders.** Allocated bytes per operation, without and with them.
Suspended reads yield on every read and return at most 4 KiB. That simulates
suspension, not disk latency.

| Workload | Suspended | Not suspended |
| --- | ---: | ---: |
| ZIP Deflate | 47,503 → 28,345 | 10,073 → 10,073 |
| ZIP LZMA | 59,621 → 37,748 | 12,221 → 12,221 |
| ZIP BZip2 | 540,700 → 517,280 | 494,656 → 494,590 |
| ZIP PPMd | 41,059,400 → 24,518,456 | not measured |
| RAR5 | 255,900 → 192,797 | 41,377 → 41,398 |
| 7z LZMA2 | 41,494 → 36,984 | 22,877 → 22,879 |
| TAR XZ | 65,518 → 57,359 | 29,405 → 29,221 |
| TAR LZip | 96,681,552 → 61,975,536 | not measured |

Do not add a pooled builder to a method that rarely suspends.

## 7z entry CRC check

| Workload | `CheckCrc` off | `CheckCrc` on |
| --- | ---: | ---: |
| 32 MiB, not compressed | 2.7 ms | 16.2 ms |
| 8 MiB, LZMA2 | 110.6 ms | 113.0 ms |
| `7Zip.LZMA.7z` | 2.75 ms | 2.78 ms |

The check runs at about 2.5 GB/s, so it only matters for stored data in memory.

## Parallel LZMA2 decoding

The archives join independent 64 MiB LZMA2 streams from `xz` in one folder. They
decode to 256 MiB and 1 GiB with a 16 MiB dictionary. Libarchive extracted the
256 MiB archive with the expected CRC. Each value is the median of three
processes with default tiering, on 22 logical processors, with the input file
cached.

| | 256 MiB sequential | 256 MiB parallel | 1 GiB sequential | 1 GiB parallel |
| --- | ---: | ---: | ---: | ---: |
| Total time | 3,040 ms | 1,156 ms | 12,073 ms | 2,329 ms |
| Time to first byte | 101 ms | 964 ms | 90 ms | 1,587 ms |
| Processor time | 3,094 ms | 3,672 ms | 12,094 ms | 18,656 ms |
| Peak working set | 72 MiB | 173 MiB | 72 MiB | 572 MiB |
| Temporary file | none | 256 MiB | none | 1 GiB |

The 1 GiB case needs a higher `MaxSevenZipParallelFolderBytes`. With the default
of 256 MiB the folder decodes sequentially. Archives with one LZMA2 block cannot
use this path.

## Findings

### LZMA2 writer stored compressible data

`Lzma2EncoderStream` compresses blocks of up to 2 MiB. One LZMA2 chunk holds at
most 64 KiB of compressed data. If a block needed more, the writer discarded the
result and stored the block without compression. The archives were valid, but most
real files did not shrink. LZMA2 is the default for `SevenZipWriterOptions`.

The writer now splits a block into chunks that share the dictionary and state.
Sizes are for whole archives with default options:

| Input | LZMA | LZMA2 before | LZMA2 after |
| --- | ---: | ---: | ---: |
| C# source, 3 MB | 12.5% | 100.0% | 12.7% |
| `SharpCompress.dll`, 3.3 MB | 37.6% | 100.0% | 37.6% |
| Source and random data, 1.7 MB | 50.7% | 100.0% | 50.8% |
| Random data, 1.5 MB | 101.4% | 100.0% | 100.0% |

Time did not change reliably. Writing the C# source allocated 1.2 MB instead of
8.2 MB. Libarchive extracted every archive with the expected content.

A block that compresses to less than about 32 KiB produces the same bytes as before.
The trial decoder, which looked for unused bytes at the end of a chunk, was removed.
No chunk had any, because the encoder writes exactly the bytes that a decoder reads.

Each 2 MiB block still starts with an empty dictionary. Matches do not reach into
an earlier block, so LZMA can compress large files better.

### PPMd dictionary cache and small entries

A reused 16 MB dictionary is cleared completely. A new one gets zeroed pages from
the operating system only where the model writes. Small entries therefore cost
more with the cache. [Large JPEG entries](image-optimization-results.md#step-4-results)
showed no such cost. Clearing only the part that was used could remove it.

### Checked ZIP reads by `ReadByte`

#1666 moved `ReadByte` into a shared helper, which adds a call. With tiering off,
reading 1 MiB from a stored ZIP entry took 9–15% longer in three comparisons,
about 2.5 ns per byte. With default tiering the ranges overlapped (+20% and −2%).
No change is needed: callers that read many bytes should use a buffer.

## Not covered

- ARM64 was not measured again. .NET Framework was not measured.
- The ARJ header change in #1605 was only measured on ARM64.
- Time to open files, disk latency and concurrent readers were not measured.
