# Step 7: multipart seeks, ARC expansion and TAR detection

Compared the [focused benchmarks](Benchmarks/RoadmapFollowupBenchmarks.cs)
at `02cb69a6` and `18932393` on macOS ARM64, .NET 10.0.14, Release.
Each run used a fresh process, in baseline/candidate then candidate/baseline
order. Times below are ranges of the two BenchmarkDotNet means in µs per
operation (three warmups, seven measured iterations, one invocation each).
Inputs are in memory. These short runs measure scaling, not disk latency.

```sh
DOTNET_TieredCompilation=0 dotnet run -c Release --project tests/SharpCompress.Performance -- \
  --scaling --filter '*MultipartSeek*' '*ArcCrunch*' '*TarDetection*'
```

## Multipart seeks (`244bff9a`)

Each operation sets 1,024 positions in preloaded 256-byte parts. Local seeks
stay inside the last part; random seeks use seed 42 across the entire source.

| Parts | Local before | Local after | Random before | Random after |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 8.2–8.6 | 5.8–5.9 | 8.2–8.6 | 5.3–5.7 |
| 8 | 47–49 | 8.7–9.0 | 37.6–37.7 | 11.7–11.9 |
| 1,024 | 4,994–5,046 | 8.7–9.2 | 2,477–2,487 | 22–24 |

The first distant seek still visits each intervening part. Subsequent seeks
check the current part, then binary-search cumulative ends. A lower bound
keeps exact boundaries on the earlier part, including repeated ends from
empty parts. The index costs one `long` per indexed part plus list capacity
(8 KiB of values for 1,024 parts). First-part seeks need no index. Setup
and warmup exclude this one-time cost from the table.

## ARC (`82fa47c5`, `3acedfeb`)

Read `ArcLzwStream` into a reused 8 KiB buffer. The fixture is the first
entry of `Arc.crunched.arc`; the synthetic input repeats two long runs
and a dictionary reset 2,048 times. Decoded lengths and SHA-256 hashes
matched the baseline outside timing.

| Input | Compressed → decoded bytes | Before µs | After µs | Before → after KiB allocated |
| --- | ---: | ---: | ---: | ---: |
| Fixture | 5,252 → 15,498 | 89.2–89.9 | 89.7–90.5 | 134.91 → 12.71 |
| Long runs | 18,433 → 1,046,528 | 744–821 | 259–266 | 4,821–4,822 → 16.77 |

Starting the bit reader after the header alone saved 5.20 and 18.07 KiB
in separate runs. Most savings came from removing the decoded lists and
output arrays. The stream still buffers actual compressed input to catch
truncation before emitting bytes. It retains LZW tables, a prefix stack
bounded by dictionary size and pending RLE state across reads. The public
`Decompress` helper still returns a list. Allocations are cumulative, not
a measurement of process peak memory.

The ordinary tiered job (omit the environment variable and `--scaling`)
reported 158 → 238 µs on the fixture, but the candidate switched from
about 342 to 74 µs mid-run. Disabling tiering removed that discontinuity
in both orders. Treat the small case as an allocation win only; short
tiered workloads can still pay the higher initial cost. The ordinary
long-run case took 831 → 324 µs and allocated 4,820.95 → 12.70 KiB.

## Zstandard TAR detection (`18932393`)

Open `Tar.tar.zst` with `ReaderFactory.OpenAsyncReader`, extract all files to
`Stream.Null` and dispose. Setup separately counted async source reads and
decoder creations. Memory-stream reads complete inline.

| Hint | Read calls | Bytes read | Decoder starts | Before µs | After µs |
| --- | ---: | ---: | ---: | ---: | ---: |
| `tar.zst` | 6 → 5 | 129,552 → 65,040 | 2 → 1 | 151 | 88–91 |
| None | 11 → 10 | 194,095 → 129,583 | 2 → 1 | 171–174 | 112–114 |
| `zip` | 11 → 10 | 194,095 → 129,583 | 2 → 1 | 176–198 | 116–119 |

The reader keeps the successful Zstandard decoder and replays one decoded
512-byte header. The extra wrapper costs about 0.13 KiB allocated per open
and holds a pooled block until disposal. Longer GNU/PAX probes reopen the
decoder. Rewinding the compressed input while retaining the decoder would
repeat read-ahead bytes. Tests cover both paths with 200,000 random bytes
on seekable and forward-only inputs. Absent and wrong hints still pay for
the seekable ZIP search to preserve factory precedence and embedded ZIPs.
