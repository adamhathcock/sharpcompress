# Step 16: reuse BZip2 and LZW TAR probes

Both codecs passed the 10% allocation gate. BZip2 saved **67%** and LZW
saved **48%** per extraction in both APIs. The reader replays the first
512 decoded bytes and continues with the same decoder, including its read-ahead.

## Measurements

Baseline `89923975`, then the BZip2-only working tree (16a), then both codecs
(16b, final code `2fc87dc`). Ran again in reverse order, each in a fresh process on macOS ARM64,
SDK 10.0.403, .NET 10.0.14. The reverse 16b run also includes the explicit
first-entry cancellation check. Same fixtures and [content checks as step 15](allocation-results-15.md).

```sh
DOTNET_TieredCompilation=0 dotnet run -c Release --project tests/SharpCompress.Performance -- \
  --scaling --filter '*CrossFormatBenchmarks*Tar.tar*'
```

Ranges of two BenchmarkDotNet means in µs; managed KiB/op from the first
run of each build. Three warmups, seven iterations, one invocation each.
Compare adjacent columns to isolate each change.

| TAR wrapper | Baseline µs | 16a µs | 16b µs | KiB baseline → 16a → 16b |
| --- | ---: | ---: | ---: | ---: |
| BZip2 | 8,571–8,788 | 4,765–4,772 | 4,689–4,703 | 1,406.6 → 459.7 → 459.7 |
| BZip2 async | 18,474–18,901 | 12,520–12,966 | 12,653–12,757 | 1,409.8 → 462.4 → 462.4 |
| LZW | 482–489 | 465–469 | 469–479 | 816.8 → 816.8 → 423.6 |
| LZW async | 489–519 | 521–535 | 526–531 | 822.2 → 822.2 → 429.7 |
| Plain | 19.9–21.0 | 19.3–23.5 | 20.7–25.8 | 17.7 → 17.7 → 17.7 |
| Plain async | 36.5–38.1 | 38.9–46.1 | 35.9–36.2 | 22.9 → 22.9 → 22.9 |
| GZip | 515–516 | 537–545 | 522–525 | 108.4 → 108.7 → 108.7 |
| GZip async | 516–541 | 521–525 | 521–539 | 110.4 → 110.4 → 110.4 |
| Zstandard | 88–99 | 85–101 | 89–96 | 29.7 → 29.7 → 29.7 |
| Zstandard async | 116–119 | 114–124 | 115–146 | 30.8 → 30.8 → 30.8 |
| LZip | 3,088–3,192 | 3,126–3,177 | 3,154–3,253 | 235.3 → 235.3 → 235.3 |
| LZip async | 16,644–16,891 | 17,006–17,105 | 16,887–16,891 | 204.4 → 204.4 → 202.1 |
| XZ | 2,826–2,877 | 2,841–2,898 | 2,825–2,844 | 236.6 → 236.6 → 236.6 |
| XZ async | 2,875–2,893 | 2,873–2,897 | 2,887–2,938 | 237.6 → 237.6 → 237.6 |

Repeated the noisy controls and LZW without `--scaling` (five warmups,
30 iterations of 30 invocations, both orders). GZip sync took 493–497,
492–502 and 489–493 µs respectively. Plain async took 33.6–34.4, 32.3–32.5
and 33.0–33.1 µs. Zstandard async stayed within 107–110 µs. No repeatable
control slowdown over 3%. LZW went from 516–521 to 477–491 µs sync and
555–567 to 523–525 µs async between 16a and 16b.

## Startup and lifetime

A separate forwarding provider and counting seekable source measured total
compressed bytes read through `ReaderFactory` without a hint, including
detection and rereads. Sync and async agreed.

| Wrapper | Decoder starts | Source bytes |
| --- | ---: | ---: |
| BZip2 | 2 → 1 | 196,632 → 131,273 |
| LZW | 2 → 1 | 165,264 → 157,070 |
| Zstandard | 1 → 1 | 129,583 → 129,583 |
| GZip | 2 → 2 | 139,503 → 139,503 |

Only the matching concrete decoder qualifies. GZip has probe-specific
behavior. Custom stream wrappers and probes that consume more than one block
reopen instead of growing the replay buffer. Compressed rewind capacity and
ZIP search order are unchanged.

An open reader now retains the decoder and one pooled header until disposal,
even before its first entry. That includes the BZip2 block index or the LZW
tables initialized on first read. LZW does not own its input; the reader
manages the source. BZip2 returns its pooled index on completion or disposal.
No new pool was needed. These allocation measurements include pool misses
and do not measure retained memory.

## Validation

All 24 decoder-count cases failed with two starts before their respective
changes and passed with one afterward. They compare ordered file names, sizes
and contents byte for byte across hints, seekability and both APIs. The
380 targeted tests also cover GNU long-name fallback, early disposal,
cancellation, source ownership, failed probes, existing recording sessions,
the 850,000-byte forward-only block and BZip2 pool returns.

All 4,888 .NET 10 Release tests passed with no skips. The multi-target
library build, net48 test build, CSharpier and `git diff --check` passed.
The net48 tests were built only on macOS.
