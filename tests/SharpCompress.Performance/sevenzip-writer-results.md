# 7z writer: one LZMA encoder per archive

**Decision: retain.** Writing many small files allocates 59% fewer bytes.

`SevenZipWriter` compresses each file independently and created a new LZMA
encoder for each one. The encoder's fixed price and probability tables cost
about 17 KB per file. The writer now owns one encoder and uses it for every
entry and for the compressed header.

## Results

Baseline `782e756e`, candidate is the same revision plus this change. Windows 11
x64, Intel Core Ultra 7 155H, SDK 10.0.405, .NET 10.0.16, Release, default
tiering. Unencrypted cases of `SevenZipEncryptionBenchmarks`: 100 files of 128
random bytes, or one file of 256 KiB, with a 4 KiB dictionary. Allocations
include the benchmark's own 1 MiB output buffer.

| Case | Bytes/op before | Bytes/op after | Change |
| --- | ---: | ---: | ---: |
| 100 files, LZMA | 2,936,084 | 1,200,011 | −59.1% |
| 100 files, LZMA, async | 2,936,191 | 1,200,600 | −59.1% |
| 100 files, LZMA2 | 2,972,000 | 1,232,348 | −58.5% |
| 100 files, LZMA2, async | 2,972,410 | 1,232,363 | −58.5% |
| One file, LZMA | 1,090,057 | 1,072,548 | −1.6% |
| `7Zip.LZMA2.7z` extraction (control) | 10,700 | 10,700 | 0% |

Times are the median of six process medians per build, interleaved in both
orders. Process medians varied by up to 21% within a build, so treat the time
changes as small and approximate.

| Case | Before ms | After ms | Change |
| --- | ---: | ---: | ---: |
| 100 files, LZMA | 6.54 | 6.33 | −3.2% |
| 100 files, LZMA, async | 7.18 | 6.82 | −5.0% |
| 100 files, LZMA2 | 6.50 | 6.22 | −4.3% |
| 100 files, LZMA2, async | 6.81 | 6.38 | −6.3% |
| One file, LZMA (control) | 27.47 | 28.18 | +2.6%, ranges overlap |

```sh
dotnet run -c Release --project tests/SharpCompress.Performance -- \
  --iterationCount 8 --warmupCount 2 --invocationCount 16 --unrollFactor 1 \
  --filter '*SevenZipEncryptionBenchmarks.Write*Encryption: "None"*'
```

## Ownership and retention

Each entry's stream disposes the encoder, which returns its dictionary, match
finder and model buffers to their pools as before. Only the fixed tables stay
allocated between entries, until the writer is released. A failed entry uses the
same path, so the next entry starts from a clean encoder.

`SevenZipStreamsCompressorTests` compares a reused encoder with a new one byte
for byte across dissimilar inputs and dictionary sizes, and after a source
failure. ARM64, suspended file I/O and encrypted timings were not measured.
