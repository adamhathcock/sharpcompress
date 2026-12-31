# Entry stream failures and disposal

The audit used `12f84527` (PR #1553 plus the TAR disposal fix). Six fixtures
reproduced a second exception during disposal in 11 sync/async cases.
Phases 1 and 2 record the original behavior and design; Phases 3–5 describe
the implementation and verification.

The [roadmap](../../docs/roadmap.md#release-risks) tracks short reads that the original probe did
not detect as faults.

## Phase 1: where cleanup can fail

The following observations describe the code at the audit commit.

[`AbstractReader`](../../src/SharpCompress/Readers/AbstractReader.cs) and its
[async counterpart](../../src/SharpCompress/Readers/AbstractReader.Async.cs)
wrap the file part's decoded stream in `EntryStream`, except for the RAR and
7Zip construction paths below. `WriteEntryTo` also opens and disposes this
stream. Advancing past an unopened entry can instead skip known compressed
bytes directly when a raw stream is available. That path bypasses `EntryStream`.

1. [`EntryStream.Dispose`](../../src/SharpCompress/Common/EntryStream.cs) and
   [`DisposeAsync`](../../src/SharpCompress/Common/EntryStream.Async.cs) normally
   drain an unfinished entry. `ShouldSkipToEndOfEntry` checks completion and
   reader cancellation first. It checks `IFaultableStream` only on the immediate
   stream. A reported fault cancels the reader and suppresses the drain.
2. If draining throws, execution never reaches inner disposal. The disposed
   flag is already set, so a second disposal cannot finish cleanup. A drain
   exception can also replace the original exception during stack unwinding.
3. Suppressing the drain still allows decoder repositioning and inner disposal.
   Sync cleanup looks up Deflate/LZMA in `IStreamStack`; async cleanup checks
   `BaseStream()` and uses `FlushAsync`. Review both before changing this path.
   TAR additionally skips unread data and padding itself unless faulted.
4. Direct archive entry streams generally bypass `EntryStream`. For example,
   `TarArchiveEntry` returns the part stream directly. The reader cancellation
   policy applies to readers, including readers obtained from archives.
   Optional checksum validation in `ReaderExtractor` and `ArchiveEntryExtractor`
   wraps the returned stream externally. A validation failure at a known
   boundary can have different recovery semantics from a mid-entry failure.

### Reader inventory

Chains run from the immediate child of `EntryStream` toward the input. The
table covers built-in readers and default providers; custom providers can
return different streams. Empty entries may use `Stream.Null`.

| Reader | Construction and cleanup implications |
| --- | --- |
| [TAR](../../src/SharpCompress/Common/Tar/TarReadOnlySubStream.cs) | `TarReadOnlySubStream` → plain input or wrapper decoder (GZip, BZip2, LZip, XZ, Zstandard or LZW). Premature EOF sets `IsFaulted` and prevents both padding skips. An exception thrown by the decoder bypasses that EOF check. |
| [ARJ](../../src/SharpCompress/Common/Arj/ArjFilePart.cs) | Stored: `ReadOnlySubStream`; methods 1–3: `LhaStream<Lh7DecoderCfg>`; method 4: `LHDecoderStream`. Only [LhaStream](../../src/SharpCompress/Compressors/Arj/LhaStream.Async.cs) signals a fault, on cancellation inside `DecodeAsync`. Pre-cancelled reads exit before decoding. |
| [RAR](../../src/SharpCompress/Readers/Rar/RarReader.cs) | `RarCrcStream` or `RarBLAKE2spStream` → unpacker and multi-volume input. Integrity checks occur on reads. `RarStream` disposes the volume stream. Distinguish incomplete unpacking from a checksum failure at the boundary. |
| [ZIP](../../src/SharpCompress/Common/Zip/ZipFilePart.Async.cs) | Provider decoder or stored stream over optional crypto and packed input. Stored data can use `DataDescriptorStream`. Descriptor or ZIP64 entries could add a non-disposing `SharpCompressStream` around the decoder that did not forward fault state at the audit baseline. |
| [GZip](../../src/SharpCompress/Common/GZip/GZipFilePart.cs) | Deflate provider over the input after header processing. `GZipChecksumValidationStream` is added by extraction with validation enabled. Opening a raw reader entry alone does not exercise that validation. |
| [LZW](../../src/SharpCompress/Common/Lzw/LzwFilePart.cs) | LZW provider over input. Plain `.Z` has no reliable expected output length for this probe. |
| [ACE](../../src/SharpCompress/Common/Ace/AceFilePart.cs) | Stored `ReadOnlySubStream`; unsupported methods fail before an entry stream is returned. |
| [ARC](../../src/SharpCompress/Common/Arc/ArcFilePart.cs) | `ReadOnlySubStream`, `RunLength90Stream`, `SqueezeStream` or `ArcLzwStream`, depending on method. `ArcEntry.Size` throws `NotImplementedException`; skip that comparison. |
| [7Zip](../../src/SharpCompress/Archives/SevenZip/SevenZipArchive.cs) | `ExtractAllEntries` uses `SevenZipReader` → `ReadOnlySubStream` → shared folder decoder. Async entry construction uses the same path. Rewind is disabled, the substream leaves the folder open, and the reader disposes it on folder change or shutdown. |

`ReadOnlySubStream` itself only disposes its input when it owns it. Neither it
nor `SharpCompressStream` implements `IFaultableStream`. A hidden fault in
those wrappers is a design risk; the probes below do not establish that
either wrapper hid a reported fault.

## Reproduction and results

Local .NET 10, macOS arm64, default providers. No fixtures were modified.
For each case in [tests/TestArchives/Archives](../../tests/TestArchives/Archives):

1. Run once on the intact bytes and once on `new MemoryStream(bytes, 0, bytes.Length / 2, false)`.
   Use `ReaderOptions.ForExternalStream` and `ReaderFactory.OpenReader` or
   `OpenAsyncReader`. For 7Zip use `SevenZipArchive` and `ExtractAllEntries`
   (or their async equivalents). For the standalone GZip check explicitly use
   `GZipReader` on `Tar.tar.gz` to bypass TAR detection.
2. Move through every entry, including directories. Open the entry stream,
   record the declared size when available, and read until zero with an
   8,192-byte buffer (`Read(byte[], offset, count)` or `ReadAsync(Memory<byte>)`).
   Count bytes returned by completed calls.
3. Catch the read exception **before** disposing. Independently catch
   `Dispose` or `DisposeAsync`, inspect its stack and record `reader.Cancelled`.
   Stop on the first exception or short entry. Dispose the reader and input.
   Entry numbers below are one-based. All intact controls reached the end.

### Confirmed duplicate exceptions

Each affected entry declared 40,372 bytes. The second exception had the same
type as the first, its stack included `EntryStream.SkipEntry` or `SkipEntryAsync`,
and `Cancelled` stayed false. These failures occurred during the retry,
before the inner stream's own disposal.

| Half-length fixture | Entry | Bytes returned | Sync read and disposal | Async read and disposal |
| --- | ---: | ---: | --- | --- |
| `Arj.method1.arj` | 2 | 8,192 | `IncompleteArchiveException` | `IncompleteArchiveException` |
| `Rar.rar` | 3 | 10,504 | `ArchiveOperationException` | `ArchiveOperationException` |
| `Rar5.rar` | 2 | 13,383 | `ArchiveOperationException` | `ArchiveOperationException` |
| `Zip.lzma.zip` | 5 | 8,192 | `DataErrorException` | `IncompleteArchiveException` |
| `Tar.tar.lz` | 5 | 8,192 | `DataErrorException` | `IncompleteArchiveException` |
| `Tar.tar.xz` | 5 | 8,192 | `DataErrorException` | Reader open failed with `InvalidFormatException` |

### Other outcomes

- **Expected fault handling:** `Tar.tar`, `Tar.tar.gz` and `Tar.tar.Z` raised
  `IncompleteArchiveException` on entry 5 in both modes. Disposal succeeded
  and the reader was cancelled.
- **Short reads without a reported fault:** `Zip.deflate.zip` (13,118 bytes),
  `Arj.method4.arj` (11,463) and `Ace.store.ace` (5,319) each returned fewer
  than 40,372 bytes in both modes. Standalone GZip returned 60,470 bytes
  versus 105,472 intact; its truncated trailer cannot supply a trustworthy
  size. Investigate detection separately. Propagating fault state alone
  cannot fix an undetected short read.
- **Failure outside entry reads:** `Tar.tar.bz2`, `Tar.tar.zst` and
  `7Zip.solid.7z` failed during reader setup; `Zip.bzip2.zip` failed opening
  entry 5; `Zip.deflate.dd.zip` failed advancing to entry 4. As a separate
  corrupt-input check, the unmodified `TarCorrupted.tar` failed advancing
  to entry 66 with `IncompleteArchiveException` in both modes.
- **Inconclusive:** `Arc.uncompressed.arc`, `Arc.squeezed.arc` and
  `large_test.txt.Z` reached the end without a reported error. That does
  not establish that all expected output was delivered.

The probe used seekable inputs and a single cut point. It did not exercise
all codecs, non-seekable wrappers, multi-volume loss, encrypted data, or
failures inside an already-open solid folder. Keep those as targeted
follow-ups. Existing TAR truncation, corrupt TAR and ARJ async tests passed
(35 tests):

```sh
dotnet test tests/SharpCompress.Test -f net10.0 --filter 'FullyQualifiedName~TarTruncatedEntryTests|FullyQualifiedName~Tar_Corrupted|FullyQualifiedName~ArjReaderAsyncTests'
```

### Short reads reproduced at `05d909a1`

Repeated the half-length probe on macOS ARM64, .NET 10 Release (SDK
10.0.405). All intact entries matched their declared lengths. The truncated
inputs below returned zero early without an exception during read or
disposal. Both reader modes returned the same counts.

| Fixture | Entry (one-based) | Intact bytes | Truncated sync | Truncated async |
| --- | ---: | ---: | ---: | ---: |
| `Zip.deflate.zip` | 5 | 40,372 | 13,118 | 13,118 |
| `Arj.method4.arj` | 2 | 40,372 | 11,463 | 11,463 |
| `Ace.store.ace` | 4 | 40,372 | 5,319 | 5,319 |

### Short reads resolved

Repeated at `41e698ed` on Windows x64, .NET 10 Release, with every ZIP, ARJ and
ACE fixture cut at 11 evenly spaced lengths. Each intact entry was hashed and
compared with the truncated read, sync and async, with `CheckCrc` on and off.

- With `CheckCrc` on, the three entries above already failed with a CRC mismatch.
  With it off they still ended early without an error. The `Arj.method4.arj` entry
  is stored, so its method 4 decoder is not involved.
- Forward-only ZIP entries with a data descriptor have no CRC to check yet, and
  ended early in both modes: `Zip.deflate.dd.zip` returned 14,174 of 15,498 bytes.
- PPMd, Reduce, Shrink, Implode, BZip2 and ARJ method 4 reported the truncation,
  but disposal decoded again and threw a second exception.

ZIP, ARJ and ACE packed data now reports an early end through
`ReadOnlySubStream.ThrowOnEarlyEnd`, whichever decoder reads it. `EntryStream`
records any `SharpCompressException` from a read, so disposal never decodes a
failed entry again. After the change no cut returned a short entry or a second
exception. `EntryStreamFaultTests` covers ten of these fixtures in both modes with
the CRC check off.

### GZip, ARC and LZW resolved

Repeated at `716da5be` with the same method. `Tar.tar.gz` holds 105,472 bytes and
was opened with `GZipReader`, seekable and forward-only.

| Input | Before | Now |
| --- | --- | --- |
| GZip data cut, `CheckCrc` on | `IncompleteArchiveException` | Unchanged |
| GZip data cut, `CheckCrc` off | 60,470 bytes, no error | `IncompleteArchiveException` |
| GZip trailer cut, `CheckCrc` on | `IncompleteArchiveException` after all data | Unchanged |
| GZip trailer cut, `CheckCrc` off | All 105,472 bytes, no error | Unchanged: only the check values are missing |
| ARC stored or packed, `CheckCrc` off | Short entry, no error | `IncompleteArchiveException` |
| ARC squeezed or crunched | Error from the decoder | Unchanged type |
| `large_test.txt.Z` | Short entry, no error | [Documented limit](../../docs/FORMATS.md#truncated-lzw-files) |

`OpenEntryStream` and extraction to a file report the same errors. The async
squeezed decoder also took a one-byte read of its header for an empty entry.
`EntryStreamFaultTests`, `GZipCrcExtractionTests` and `ArcReaderAsyncTests` cover
these cases.

### Skipped entries and RAR data

The same cuts exposed two more silent losses at `e2fcbafd`, in sync and async.

- **Skipping.** `MoveToNextEntry` past an unread truncated entry ended the ARJ,
  ACE, ARC and RAR readers without an error, so later entries were missing. ZIP
  and TAR already failed. Every reader that skips raw data now checks that the
  last byte of the entry exists.
- **RAR data.** With `CheckCrc` off, a truncated RAR4 entry could return its full
  declared size with wrong bytes. For example, `Rar.solid.rar` cut at 20,000 bytes
  returned 45,056 bytes for its second entry. The volume streams compared a read
  count with a negative number, so they never noticed the end of the input. They
  now throw `IncompleteArchiveException`, for reader and archive entries.

A cut between two entries stays undetectable in formats without a required end
marker. `EntryStreamFaultTests` covers both fixes.

### Failed RAR entry opens

`RarArchiveEntry` released its stream after a failed open, but an exception from
that cleanup replaced the original one, in sync and async. Now the original
exception is kept. `RarArchiveEntryStreamTests` fails the read and the disposal
together for RAR4 and RAR5, and checks that the decryptor is disposed once.

### Solid RAR entries opened directly

Checked at `391bc0e2` with 15 RAR archives, sync and async. Every other entry was
closed after 0, 1, 100 or 5,000 bytes. In a second run, earlier entries were not
opened at all.

| Case | `CheckCrc` on | `CheckCrc` off |
| --- | --- | --- |
| Partly read, then next solid entry | Can fail with a CRC or decoder error | Can return wrong bytes without an error |
| Skipped, then next solid entry (RAR5) | CRC or size error | Can return wrong bytes without an error |
| Skipped, then next solid entry (RAR4) | `NullReferenceException` | `NullReferenceException` |

Skipping an empty RAR4 entry that has packed data also breaks the next entry.
Examples are `Rar5.mixed.best_solid.rar` entry 2 and `Rar4.mixed.ppm_solid.rar`
entry 4. `RarReader` and `ExtractAllEntries()` return the correct data.

**Decision:** no code change for this release. Decoding the rest of an entry on
disposal and rejecting entries opened out of order were tried and declined. The
[limit is documented](../../docs/FORMATS.md), and wrong bytes with `CheckCrc` off
remain a known risk. No regression test was added.

### TAR truncation and damaged listings

Checked at `bc8a80b9` with first entries of 511, 512 and 513 bytes, sync and async.

| Input | Reader | Archive |
| --- | --- | --- |
| Intact, entry closed after one byte | Advances to the next header | Lists and opens the next entry |
| Last data byte missing | Error on a full read or on closing a partial read | Listing fails before it returns the entry |
| Data complete, padding missing | Returns all data, then ends | Listing fails before it returns the entry |

A cut TAR entry therefore cannot be opened directly from an archive. These
results needed no change to the TAR code. `TarTruncatedEntryTests` covers them.

The same check found that a **second** listing of a damaged archive ended without
an error and returned only the entries before the damage. This affected TAR, RAR,
ZIP and 7z through `Entries`, and RAR and 7z through `EntriesAsync`. The entry
caches now repeat the first error. `DamagedArchiveListingTests` covers each format.

### ZIP decoder ownership

Two 100,000-byte entries were read at `2b3940a8` through Archive and Reader, sync
and async, completely and partly. A counting provider recorded each decoder.

| Layout from `ZipWriter` | Bytes and next header | Decoders disposed before | Now |
| --- | --- | --- | --- |
| Classic and ZIP64, seekable output | Correct | Once each | Once each |
| Data descriptor, non-seekable output | Correct | Never | Once each |

The non-disposing wrapper around descriptor entries affected every compression
method except the built-in ZStandard decoder. For PPMd it also kept the dictionary
out of the volume cache. The wrapper now owns the decoder, and the packed stream
below it still keeps the source open. `ZipDecoderDisposalTests` covers PPMd with
both `LeaveStreamOpen` values and checks that two entries use the same dictionary.

### Cut ZIP archive that contains a stored ZIP

`Zip.none.issue86.zip`, cut to between 60% and 90%, opens as an archive with one entry
instead of seven and no error. It contains another ZIP file stored without
compression. When the outer directory is missing, the search from the end finds the
directory of the inner file. The result is a valid archive, so this stays as it is.

### RAR decoder coverage

An instrumented copy of the library recorded which single-volume RAR fixtures reach
the older decoders.

| Path | Fixture |
| --- | --- |
| PPMd H, paused and resumed, solid | Only `Rar4.mixed.ppm_solid.rar`, entries 1 to 3 |
| RAR 2.0 audio | None. `Rar.Audio_program.rar` uses a filter instead |

`RarLegacyAudioTests` builds a RAR 2.0 audio stream with one channel. It checks that
one long entry and two solid entries give the same bytes for several read sizes.
It does not compare the result with unrar, and does not cover several channels.

Existing tests cover short and long RAR5 entries with different tables
(`RarMixedArchiveTests`, `RarUnpackScratchTests`), split and encrypted entries
(`RarCryptoWrapperTests`), checksums (`RarCrcExtractionTests`), and partial reads
(`RarPartialReadTests`).

A corruption probe changed or cut 42 RAR fixtures in 1,105 random ways, with
`CheckCrc` on. Archive and Reader, sync and async, never returned wrong bytes for an
entry with a stored checksum, and none stopped responding. Remaining limits:

- A changed bit at offset 245 of `Rar.malformed_512byte.rar` gives a
  `NullReferenceException` from Reader.
- Random bytes at offset 57,199 of `Rar.encrypted_filesAndHeader.rar` give an
  `OverflowException`.
- For some cut headers, sync throws `EndOfStreamException` where async throws
  `IncompleteArchiveException`.

## Phase 2: failure and disposal contract

This section defines the target behavior for the remaining phases. It applies
to sync and async reader entry streams, including explicit skips and the
implicit skips performed by disposal. Direct archive streams share the cleanup
rules; only a reader can be cancelled. No new public API is required.

### When to report a fault

The stream that knows the format or decoder state sets `IsFaulted` before
propagating a failure if it can no longer safely finish the entry. Finishing
includes consuming required padding, restoring the input position and retaining
any decoder state needed by the next entry in a solid archive. Once set, the
flag remains true for that stream. Reading the flag must never perform I/O.

Base the decision on the state at the failure site. The same exception type
can occur before any input is consumed or after a decoder has lost its place.

| Event | Required behavior |
| --- | --- |
| Argument error or cancellation before decoding starts | Preserve the error and stream state. A valid retry can continue at the same byte. |
| Zero-length read or positive short read | Keep the entry open. Neither result establishes EOF. |
| Healthy partial read followed by disposal | Drain and align normally unless the reader was explicitly cancelled. The next entry must remain readable. |
| Premature EOF with required bytes outstanding | Report truncation and mark the stream faulted. A shorter payload must not be treated as successful completion. |
| Decoder failure or cancellation after consuming input | Allow retry only if the decoder can resume consistently. Otherwise mark the stream faulted and propagate the original exception, including cancellation. |
| Checksum mismatch after the boundary is established | Report the mismatch once. Allow advancement only if the next position and any shared decoder state are valid. Never repeat validation during cleanup. |
| Destination write failure or caller cancellation outside the decoder | Do not infer decoder damage. Preserve the caller's error and follow normal partial-read cleanup when safe. |

If the format cannot establish whether the reader can resume safely after a
decoder failure, cancel the reader. A decoder fault does not authorize seeking
past compressed data or reconstructing shared state from an assumed offset.

### Error precedence and lifecycle

1. **Read or explicit skip fails irrecoverably.** Propagate the original
   exception with its stack intact. Further reads or skips on the faulted
   entry must fail without touching input. Preserve existing format-specific
   exceptions for these explicit retries. Disposal must neither retry the
   operation nor throw the same error again.
2. **Disposal discovers the first failure.** Stop the drain or repositioning
   operation immediately. Propagate that failure after cleanup, even when a
   later cleanup step also fails. If the boundary is unsafe, cancel the reader
   before disposal exits. A second disposal is a no-op.
3. **Release resources on every path.** Attempt each owned cleanup once,
   including after a failed drain. Skip decoder flush, padding, validation
   and repositioning that would consume or replay faulted input. Respect
   `LeaveStreamOpen` and ownership of shared folder and volume streams.
   Surface an independent cleanup error when it is the first failure. Where
   SharpCompress controls both the operation and cleanup, preserve the first
   exception if both fail. A stream cannot observe unrelated exceptions
   unwinding through a caller's own `using` block.
4. **Advancement.** By the time an entry with an unsafe boundary is disposed, its reader must
   report `Cancelled`. Subsequent `MoveToNextEntry` and `MoveToNextEntryAsync`
   must throw `ReaderCancelledException` without reading another header.
   Explicit reader cancellation is sufficient to suppress draining; it does
   not by itself mean the decoder faulted.

### Acceptance checks for implementation

- Use [ARJ cancellation tests](../../tests/SharpCompress.Test/Arj/ArjReaderAsyncTests.cs)
  as controls for pre-cancellation and interrupted decoding. Add method 1
  truncation: the first read fails, disposal performs no further reads and
  advancement reports cancellation.
- Use [TAR truncation tests](../../tests/SharpCompress.Test/Tar/TarTruncatedEntryTests.cs)
  as the EOF control. Repeat with `Tar.tar.lz` to cover an exception thrown
  below the TAR substream. Check explicit retry without additional input.
- Inject a first failure during disposal, then a secondary cleanup failure.
  Assert exception identity, cancellation, disposal counts, and external
  stream ownership. Repeat with an earlier read failure and with a healthy
  partially read entry followed by a second entry.
- Exercise `ReadByte`, array and memory reads, zero-length requests, explicit
  skip and `WriteEntryTo` where applicable. Run sync and async paths, including
  async-only input. Verify a boundary-safe checksum failure permits advancement.

## Phase 3: shared implementation

`SharpCompressStream` and `ReadOnlySubStream` forward an immediate child's
fault through the internal interface. This covers nested transparent wrappers
without walking arbitrary provider stacks. Format-aware streams must report
their own failures where they know the decoder can no longer resume.

`EntryStream` checks for a fault before attempting drain or rewind. A failed
drain cancels the reader unless it reached a safe, independent entry boundary.
Inner disposal runs in `finally`. Reader-owned
copy and skip operations mark an exception in flight so cleanup cannot replace
it. A zero-length request no longer marks an entry complete. See
[EntryStreamDisposalTests](../../tests/SharpCompress.Test/EntryStreamDisposalTests.cs).

## Phase 4: confirmed failures

All 11 duplicate exceptions in the audit reproduced in
[EntryStreamFaultTests](../../tests/SharpCompress.Test/EntryStreamFaultTests.cs)
before the format fixes and passed afterward.

- ARJ marks failures inside LHA decoding, after argument and cancellation checks.
- RAR marks failed unpacking and premature end of output. CRC and BLAKE2
  checks run after unpacking, so they can distinguish an error at EOF.
- ZIP's LZMA decoder reports failures, preserving the resumable buffered
  input fill when cancellation occurred before any output was delivered.
- TAR reports exceptions thrown while reading the payload or padding,
  including nested LZip and XZ failures. Only direct archive streams drain
  on inner disposal; the reader owns that decision for streaming entries.

The silent short reads and failures before opening an entry in Phase 1
remain separate detection issues. These changes address cleanup after a
reported failure.

## Phase 5: regression coverage

| Scenario | Evidence |
| --- | --- |
| First read or drain error survives a second cleanup error; owned cleanup runs once | `EntryStreamDisposalTests` uses distinct exceptions and checks object identity, read counts and disposal counts. |
| Nested wrappers, explicit skip, zero-length reads and external stream ownership | `EntryStreamDisposalTests` covers sync and async cleanup with `SharpCompressStream` and `ReadOnlySubStream`. |
| Mid-entry decoder failure and explicit retry | `EntryStreamFaultTests` checks the original exception type, rejection of a subsequent read, reader cancellation, and external input lifetime. |
| Destination failure followed by truncation, pre-cancellation, invalid arguments, partial reads and explicit reader cancellation | `TarTruncatedEntryTests` includes forward-only and async-only inputs and checks the next entry after a healthy partial read. |
| Recoverable buffered cancellation | `LzmaStream_ResumesCanceledBufferedInputFill` and `Lzma2AsyncBufferingTests` check retry after a partial raw LZMA fill or a complete LZMA2 chunk. An incomplete LZMA2 chunk still reports `DataErrorException` on retry without consuming more input. |
| Integrity failure at EOF | [RarCrcExtractionTests](../../tests/SharpCompress.Test/Rar/RarCrcExtractionTests.cs) covers CRC and BLAKE2 failures, independent advancement and solid cancellation. |

The last check exposed a second validation attempt during RAR disposal.
`RarStream` now reports the fault and uses `IEntryBoundary` to confirm both
packed and unpacked lengths before allowing a non-solid reader to continue.
This never changes the result of the original integrity check.

### Final verification

- .NET 10 on macOS arm64: 4,980 tests passed, zero failures or skips.
- Release library build: `net48`, `netstandard2.0`, `netstandard2.1`, `net8.0`
  and `net10.0` compiled without warnings or errors.
- The `net48` test project compiled. Runtime tests were limited to .NET 10
  because Mono was unavailable.
- CSharpier and Git whitespace checks passed.
