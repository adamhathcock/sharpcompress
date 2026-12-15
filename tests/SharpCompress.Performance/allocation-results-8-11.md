# Steps 8–11: legacy ZIP decoders

BenchmarkDotNet, Release, macOS ARM64, .NET 10.0.14. Use the ordinary job
(five warmups, 30 measurements of 30 invocations) with JIT tiering disabled.
Each invocation opens a new ZIP archive over fixture bytes in memory, copies
the selected entries to `Stream.Null` and disposes the archive. Async reads
complete inline here. The separate setup pass logs sync source reads, entry
names, sizes and SHA-256 digests.

```sh
DOTNET_TieredCompilation=0 dotnet run -c Release --project tests/SharpCompress.Performance -- \
  --filter '*ZipCodecBenchmarks*shrink*' '*ZipCodecBenchmarks*reduce1*' \
  '*ZipCodecBenchmarks*implode*' '*ZipCodecBenchmarks*deflate*'
```

## Combined results

Paired the benchmark assembly from `ee9a11e9` with the library from
`10454523` or `73e7c87`. Ran baseline/candidate, then candidate/baseline in
fresh processes. Times are ranges of the two means, rounded to µs; allocation
is KiB per archive from the first pair. All 34 setup records matched in order
across runs, including names, sizes and hashes. Deflate and Deflate64 controls
showed no repeatable slowdown over 3%.

| ZIP selection | Before µs | After µs | Before → after KiB |
| --- | ---: | ---: | ---: |
| Shrink | 452–467 | 426–428 | 469.74 → 277.36 |
| Shrink async | 449–476 | 423–424 | 470.86 → 278.51 |
| Reduce1 mixed | 561–562 | 561–571 | 266.47 → 131.92 |
| Reduce1 mixed async | 2,002–2,031 | 1,963–1,967 | 280.65 → 146.19 |
| Reduce1 only | 472–476 | 472–479 | 57.99 → 19.65 |
| Reduce1 only async | 1,917–1,942 | 1,892–1,898 | 72.27 → 33.89 |
| Implode | 458–462 | 254–256 | 177.20 → 67.24 |
| Implode async | 2,517–2,542 | 1,067–1,072 | 178.35 → 73.49 |

## 8. Shrink code table (`eba434c0`)

`Zip.shrink.zip` contains two Shrunk entries and a stored file. The decoder
uses codes directly as indices. A hash table's 50% load factor had doubled
allocation without providing any usable slots. Reducing 16,384 entries to
8,192 saves 96 KiB per decoder. The remaining 96 KiB array is still a large
object. No pool or shared dictionary is involved. The new boundary test
fills the dictionary and decodes code 8,191.

With this change alone, sync allocation fell from 469.74 to 277.35 KiB and
async from 470.86 to 278.47 KiB. `Zip.reduce1.zip` also has a Shrunk entry:
its sync allocation fell from 266.47 to 170.13 KiB **before changing Reduce**.

## 9. Match history (`121c1d84`)

Reduce needs 512, 1,024, 2,048 or 4,096 bytes of zero-initialized history,
depending on the factor, instead of 16 KiB. The two Reduce1 entries saved
31 KiB together. Rechecking the array length in the sync loop took 569–573 µs
versus 540 µs before; caching it once per read took 552 µs in the next run.
Implode's 64 distance codes and up to seven low bits require at most 8 KiB.
A single fixed bound covers both modes and saves 56 KiB per decoder compared
with 64 KiB. The fixture exercises both modes, saving 112 KiB in total.

## 10. Implode input (`33a704d1`)

The two Imploded entries contain 19,828 and 2,942 compressed bytes. Reading
up to 1 KiB at a time took **22,805 → 58** backing reads, including headers
and the stored entry. One-byte requests fell from 22,770 to zero. Both runs
fetched 63,574 bytes and decoded 100,926. A known-size bounded substream
permits read-ahead; arbitrary caller streams retain exact reads.

Relative to step 9, sync allocation rose from 65.02 to 67.07 KiB and async
from 66.32 to 73.47 KiB. Each bounded decoder holds at most 1 KiB of input.
Batching alone reduced async time from 2,452 to 1,592 µs. Consuming available
bytes directly in the bit reader instead of awaiting a helper per byte
reduced it further to 1,066 µs. Tests force suspended short reads and
cancellation, switch APIs mid-payload and verify an unread trailer.

## 11. Reduce follower storage (`73e7c87`)

`reduce1-only` opens the same archive but extracts only the two Reduce1
entries (85,428 bytes). After step 9 these cost 27.00 KiB sync and 41.25 KiB
async. Sharing empty follower rows and initializing the two invariant lookup
tables once per type brought them to 19.65 and 33.89 KiB. Populated rows
remain private to each decoder. The shared tables retain 256 bytes of bit
counts and 17 unsigned masks plus array headers. No speedup is claimed for
Reduce; isolating the entries exposed savings hidden by the Shrink dictionary.

Validation: all 4,856 .NET 10 tests passed. All library targets and the
net48 test project built on macOS; net48 tests were not run.
