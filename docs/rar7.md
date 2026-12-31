# RAR 7 read support: decision and implementation plan

**Status: step 1 complete for the RAR 7.22 solid fixture.** Both entries use
version 0 and pass on the existing decoder. Steps 2–4 remain conditional on
a workload requiring them. RAR 7 uses the RAR5
container. The writer version alone cannot tell us whether SharpCompress needs
a new decoder path. Keep signature detection and the read-only API unchanged.

### Verified sample

Generate the two ASCII inputs with Python 3, then pack in the order shown:

```python
from pathlib import Path

for name, start in [('first.txt', 0), ('second.txt', 100)]:
    Path(name).write_bytes(''.join(
        f'record {i:04d}: value {i*i%997:03d}\n' for i in range(start, start+500)
    ).encode('ascii'))
```

```sh
rar a -cfg- -s -ds -qo- Rar7.solid.rar first.txt second.txt
rar t Rar7.solid.rar
rar x Rar7.solid.rar out/
```

RAR 7.22 passed `rar t`. Its extracted files and the baseline SharpCompress
Archive and Reader output matched both originals byte for byte. Each input
has 11,500 bytes. Both file headers declare method 3 and a 1 MiB dictionary.

| Input | Compression vint (offset) | Solid continuation | Input SHA-256 |
| --- | --- | --- | --- |
| first.txt | `0x0d80` (38) | No | `2f9a540f7c35db865f6d88765c4f0d3d11fd28aa144f7543cb9d9f7deb7c1ae0` |
| second.txt | `0x0dc0` (964) | Yes | `71ea4ea121d65dde5eb40c2e10ce790415f09527c7ce8e109d7b8676d0136a31` |

Offsets apply to `tests/TestArchives/Archives/Rar7.solid.rar`; timestamps
and other metadata may vary when regenerating it.

## 1. Decide what the archive needs

Obtain a redistributable sample or generate one with RAR 7. Record the writer
version, command, input hashes and per-entry compression information. Verify
the archive with `rar t` and compare extracted bytes with the originals.
Run the same sample through SharpCompress before changing code.

Inspect the raw compression information vint in each file header, including
earlier entries in a solid stream. Use the [RARLAB format note](https://www.rarlab.com/technote.htm)
to interpret the low six bits and compatibility flag:

| Header | Decision |
| --- | --- |
| Version 0 | Exercise the existing RAR5 path. If it passes, keep the regression test and stop. Investigate any failure separately, including the configured dictionary limit. |
| Version 1, bit `0x100000` set | Parse the extended dictionary fields and use version 0 decoding for this entry. Stop after step 2 if this covers the workload. |
| Version 1, bit `0x100000` clear | For compressed data, implement steps 2 and 3. Stored entries need no distance decoder. |
| Other version | Report unsupported compression on extraction. Never guess the decoder. |

Check the decision per entry. A solid archive can require both decoding modes.
If the only samples exceed supported window sizes, decide whether step 4 is
justified before committing to extraction support.

## 2. Parse and bound the dictionary

- In `Common/Rar/Headers/FileHeader.cs` and `FileHeader.Async.cs`, replace
  the 16-bit compression information read with a wider vint read. Share one
  parser for file and service headers. Keep the encoded version separate from
  the effective decoder; the current `version + 50` maps version 1 to 51,
  which `UnpackV2017` does not dispatch.
- Preserve method, solid flag and directory handling. For version 0 retain
  the four-bit exponent. For version 1 use `N = (info >> 10) & 31` and
  `F = (info >> 15) & 31`. Compute `baseBytes = 131072UL << N` and
  `bytes = baseBytes + (baseBytes / 32) * F`. Validate the format maximum
  (1 TiB) and keep the result wide through validation.
- Preserve metadata listing where possible. Before renting or reusing a
  decoder window, enforce `DictionarySizeLimits.Rar5` (default 64 MiB) and
  implementation limits before narrowing. Distinguish invalid fields from
  unsupported sizes. Test large declarations without allocating those windows.
- `UnpackV2017` wraps positions with `MaxWinMask`, which requires a
  power-of-two window. For fractional sizes, implement and test exact wrap
  arithmetic across copies, filters, output and solid history, or explicitly
  reject these sizes until needed. Never truncate the fraction.

## 3. Extend the existing RAR5 unpacker

Compare a pinned current [UnRAR source release](https://www.rarlab.com/rar_add.htm)
with `Compressors/Rar/UnpackV2017`. The bundled reference predates RAR 7.
Check `compress.hpp`, `arcread.cpp`, `unpack.cpp` and `unpack50.cpp`.

- Update both dispatch paths in `Unpack.unpack_cpp.cs`. Select 64 base or
  80 extended distance codes by effective decoder version, independent of
  dictionary size. Update table storage, lengths and offsets in both
  `Unpack.unpack50_*` implementations and shared table definitions.
- Read extended distance bits with sufficiently wide arithmetic. Validate
  distances against the supported window and available history before
  narrowing or copying. Cover repeated distances and block table reuse.
- Preserve solid history across mode changes and volume boundaries. Verify
  decoder resets between independent streams and resumption after partial reads.

## 4. Separate decision for large windows

Keep the default memory limit unchanged. If real workloads require windows
beyond the current array or index limits, scope segmented storage, wide
positions, memory budgets and opt-in large-memory tests separately. Raising
the configured limit alone cannot address those constraints.

## Acceptance criteria

- Add fixtures under `tests/TestArchives` and tests in `tests/SharpCompress.Test/Rar`.
  Verify actual header bits for each fixture. Include version 0 controls,
  compatibility mode, native version 1, and mixed solid and split archives
  for the supported scope. Use small header tests for boundary values.
- Compare names, sizes and full output hashes through Archive and forward-only
  Reader APIs, sync and async. Cover non-seekable readers, cancellation,
  `LeaveStreamOpen`, truncated tables, unknown versions and limit violations.
- Run `dotnet test tests/SharpCompress.Test -f net10.0 --filter FullyQualifiedName~Rar`,
  then the full net10.0 suite and a multi-target library build.
- Update `docs/FORMATS.md` and the RAR skill reference with verified modes
  and size limits. Document any configuration guidance in `docs/USAGE.md`.
  Claim only the combinations verified by extraction tests.
