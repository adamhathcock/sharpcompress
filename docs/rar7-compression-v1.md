# RAR 7: compression version 1 read support

**Status:** all four phases implemented. [PR #1689](https://github.com/adamhathcock/sharpcompress/pull/1689)
verifies a RAR 7.22 solid archive using compression version 0. That fixture
serves as a regression control. This work covers the two version 1
modes. Keep RAR5 signature detection, the read-only API and the default 64 MiB
`DictionarySizeLimits.Rar5` unchanged.

## 1. Establish independent test cases

Use the [RARLAB format note](https://www.rarlab.com/technote.htm) for file and
service headers. Compare the implementation with [UnRAR 7.3.3](https://www.rarlab.com/rar/unrarsrc-7.3.3.tar.gz),
especially `arcread.cpp`, `compress.hpp`, `unpack.cpp` and `unpack50.cpp`.
The bundled reference predates version 1.

Inspect the raw compression information vint for **every** entry, including
solid predecessors and split parts. Select the mode per entry:

| `info & 0x3f` | `info & 0x100000` | Dictionary fields | Distance codes for compressed data |
| --- | --- | --- | --- |
| 0 | — | Version 0 | 64 (control) |
| 1 | Set | Version 1 | 64 (compatibility) |
| 1 | Clear | Version 1 | 80 (native) |
| 2–63 | Either | Unknown | Reject extraction |

- Generate known inputs and record writer version, commands, raw fields, names,
  lengths and input SHA-256 hashes. Verify with `rar t` and compare reference
  extraction with the originals. Record baseline SharpCompress results.
- Try appending to a version 0 solid archive with a larger dictionary for
  compatibility mode. If needed, construct a small compatibility fixture by
  updating the dictionary metadata, header length and CRC of a version 0 file.
  Identify any constructed fixtures explicitly and verify them independently.
- Obtain native compressed data with an 80-code table. Relabeling a version 0
  payload cannot exercise this path. If the writer requires a large window,
  seek a small reference-verified test vector whose matches fit a CI-sized
  window. Keep large reference archives outside the normal test run.
- A version 0 result satisfies only the control. Track missing fixtures as
  blockers for the corresponding support claims.

### Reference vectors

`Rar7.writer.*.rar` came directly from RAR 7.22 for macOS. Reading stdin
keeps the requested dictionary even for small inputs. Use `rar a -cfg- -mt1
-m1 -md6g -sifirst.txt` with the ASCII bytes from `Rar7WriterInteropTests.Original(0)`
on stdin. The native compression vint is `81 f9 20` (`c1 f9 20` for a solid continuation).

- `meta`: add `-ams -tk20260102030405 -qo+ -zcomment.txt meta.rar` with the
  UTF-8 comment `RAR 7.22 – native` without a newline. The archive metadata
  and quick-open record are skipped; only the comment and file are read.
- `solid`: add `-s -ds -pfixture -qo- solid.rar`, then update the same archive
  with `-sisecond.txt` and `Original(1)` to exercise encrypted solid history.
- `split`: add `-s -ds -hpfixture -v3k -qo- split.rar`. The encrypted first
  header has unknown unpacked size; the last part declares 27,600 bytes.
- `large`: use `-siwide.bin -qo- large.rar` with bytes 0 through 255 repeated
  to 5 GiB. Run with `SHARPCOMPRESS_RAR_LARGE=1` on a 64-bit process to
  check the entire output against the input SHA-256. This tests window growth;
  the constructed wide-distance vector separately exercises a distant match.

All passed `rar t -mdx6g -pfixture` starting at the first volume. The small
archives also matched their input byte for byte with `rar p -inul`.

The `Rar7.{compat,native,mixed,split.part1,split.part2}.rar` fixtures are
constructed RAR5 blocks, independently checked with RAR 7.22 `rar t` and
`rar p -inul` on each archive (start at part 1). All use method 3 and a
1 MiB dictionary. Baseline SharpCompress rejected the compatibility vint as
too large and rejected native data as unknown compression method 51.

The first block defines four two-bit main symbols (65, 257, 258, 262),
two one-bit distance symbols (0 and the last of 64 or 80), and symbols 0
and 1 in both one-bit low-distance and repeat tables. It emits literal A
and a two-byte match at distance 1. The second block reuses the tables
to repeat the match then copy three bytes at the cached distance. The mixed
archive switches from compatibility to native, omitting the literal in
the second entry so its first match requires solid history. The split archive
divides the native packed stream after 70 bytes, inside the table.

| Entry | Original bytes | SHA-256 |
| --- | --- | --- |
| `a.txt` | `AAAAAAAA` | `c34ab6abb7b2bb595bc25c3b388c872fd1d575819a8f55cc689510285e212385` |
| `b.txt` | `AAAAAAA` | `0f0cf9286f065a2f38e3c4e4886578e35af4050c108e507998a05888c98667ea` |

`Rar7.resume.rar` is a constructed native stream with a 1 MiB window. It starts
with 32 `A` bytes and one `B`, followed by 400 matches of length 3,074 at
distance 33. RAR 7.22 verified the 1,229,633 output bytes (SHA-256
`46f243878b7ef98191076c836b6af3b4d24d24fb12767775c74f7c3f4d390550`).
The tests compare the complete output with the original byte patterns.

## 2. Parse both modes and enable compatibility extraction

In `Common/Rar/Headers/FileHeader.cs` and `FileHeader.Async.cs`, read a wide
vint with range checks and share one parser across sync/async file and service
headers. Keep the encoded version separate from decoder selection. Preserve
method, solid flag, directory handling and legacy RAR dispatch.

- Version 0 uses `N = (info >> 10) & 15` and `F = 0`. Version 1 uses
  `N = (info >> 10) & 31` and `F = (info >> 15) & 31`.
  Compute `baseBytes = 131072UL << N` and
  `bytes = baseBytes + (baseBytes / 32) * F` in wide arithmetic.
- Reject declarations above 1 TiB as malformed. Preserve listing for valid
  unsupported sizes and unknown versions where possible. Check the configured
  limit and implementation bounds before narrowing, renting or reusing a
  window. Preserve existing limit errors. Reject unsupported features explicitly.
- Route compatibility entries through the existing version 0 decoder. Stored
  entries require no distance table. Reject unsupported compressed modes before
  extraction until their decoder is ready.
- Preserve the exact fractional size for the segmented window in phase 4.

Test synthetic headers without allocating declared windows: version 0 exponent
15, version 1 exponents 15/16, fractions 0/1/31, exactly 64 MiB and just above,
exactly 1 TiB and above, truncated vints, and versions 2 and 63. Verify a real
compatibility payload through both APIs before claiming compatibility support.

## 3. Decode native version 1

Update both dispatch paths in `Compressors/Rar/UnpackV2017/Unpack.unpack_cpp.cs`.
In `PackDef.compress_hpp.cs`, shared table storage and both `Unpack.unpack50_*`
implementations, allow space for 80 distance codes. Use the selected count for
the actual table length and offsets of the low-distance and repeat tables.
Select by effective compression mode even for small dictionaries.

- Read extended distance bits with wide unsigned arithmetic. Validate new and
  repeated distances against the window and initialized history before copying
  or narrowing. Test table reuse, truncated tables and high distance symbols
  without allocating multi-gigabyte windows.
- Preserve solid history and valid table state across entries, partial reads
  and volume boundaries. Match UnRAR's table replacement rules on mode changes.
  Reset state for independent streams.
- Verify native extraction, a mixed-mode solid stream and a split archive
  separately. Record gaps explicitly if any reference fixture is unavailable.

## 4. Fractional and segmented windows

`Rar5Window` tracks absolute 64-bit positions. Only storage access wraps, at
the exact declared size. Segments are allocated sequentially as needed, up to
1 MiB each. The minimum first allocation remains 256 KiB. The configured limit
applies to the full declaration before allocation or reuse, with a 64 MiB
default. Solid entries can change compression mode while retaining the same
dictionary size. Independent entries reset history and repeated distances.

Two constructed fixtures were verified with RAR 7.22:

- `Rar7.fraction.rar` (`rar t`): a 1,081,344-byte native dictionary, two delta
  filters spanning the 1 MiB segment boundary and the fractional wrap, then a
  compatibility entry relying on solid history. SHA-256 of concatenated output
  from `rar p -inul` is `f39d9f23c8da072e5cf5c4b9b4bb878c71d2567ec6d9bf70e1b59e6e1d22b2ad`.
- `Rar7.wide.rar` (`rar t -mdx5g`): a 4,224 MiB native dictionary and a slot 64
  match at distance 4 GiB + 1 byte. The output begins with `B`, then 4 GiB of
  `A`, followed by the match copying `B` and 3,588 `A` bytes (CRC32 `208441fe`).
  The normal suite checks default-limit rejection. The opt-in tests extract
  through the sync Archive and async non-seekable Reader and check the distant
  marker and full length. Run on a 64-bit process with at least 5 GiB available:

```sh
SHARPCOMPRESS_RAR_LARGE=1 dotnet test tests/SharpCompress.Test -f net10.0 --filter FullyQualifiedName~Wide_Distance_Extraction
```

The 1 TiB format boundary is tested with a small payload. The largest actual
history exercised is just over 4 GiB.

## Acceptance for each enabled mode

Add fixtures under `tests/TestArchives/Archives` and tests under
`tests/SharpCompress.Test/Rar`. Assert raw header bits independently of the
parser. Compare entry order, names, sizes and full output hashes through sync
and async Archive and forward-only Reader APIs. Include non-seekable input,
cancellation, `LeaveStreamOpen`, partial reads and deterministic error cases.
Update `docs/FORMATS.md`, `docs/USAGE.md` and the RAR skill reference with
verified combinations, limits and remaining exclusions.

```sh
dotnet csharpier format .
dotnet test tests/SharpCompress.Test -f net10.0 --filter FullyQualifiedName~Rar
dotnet test tests/SharpCompress.Test -f net10.0
dotnet build src/SharpCompress
dotnet csharpier check .
```
