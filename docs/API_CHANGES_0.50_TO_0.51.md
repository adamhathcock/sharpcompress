# Migrating from SharpCompress 0.50 to 0.51

This guide covers the principal public API changes since 0.50.12. If you're
upgrading from 0.50.0, see [changes in the 0.50 patch releases](#changes-in-the-050-patch-releases).

## Breaking changes

### Nullable entry CRCs

`IEntry.Crc` and `Entry.Crc` changed from `long` to `uint?`. Rebuild consumers
and update custom implementations to return `uint?`. A stored zero is valid.
An absent or unavailable CRC is `null`, including a split RAR file whose
whole-file CRC is not yet known. ARC reports its 16-bit CRC as a `uint`.

Use `if (entry.Crc is uint crc)` to handle a known value. For callers that
intentionally treat missing values as zero, use `long value = entry.Crc ?? 0u;`.
This metadata change does not disable checksum validation.

### Target frameworks

SharpCompress no longer ships a `net6.0` assembly. NuGet selects the
`netstandard2.1` assembly for .NET 6 and 7 projects. Target .NET 8 or later
to use the runtime-specific optimizations.

### Archive detection and information

`ArchiveFactory.GetArchiveInformation(...)` and
`GetArchiveInformationAsync(...)` have been removed, as has
`SharpCompress.Archives.ArchiveInformation`.

Use the types in `SharpCompress.Detection` instead:

- `ArchiveDetector.DetectArchive(...)` or `DetectArchiveAsync(...)` identifies
  the container, outer compression, and supported APIs without enumerating
  entries.
- `ArchiveInspector.InspectArchive(...)` or `InspectArchiveAsync(...)` collects
  detailed metadata, including entry counts, sizes, and encryption information.
  Inspection can require a full sequential scan.
- Replace the former `Type` property with `detection.ContainerType` and
  `SupportsRandomAccess` with
  `detection.SupportedApis.HasFlag(ArchiveAccessMode.Archive)`. If you use
  `InspectArchive`, get the `ArchiveDetection` from the returned
  `ArchiveInformation.Detection` property.

### Entry timestamps

Entry timestamps now use `DateTimeKind.Local` across formats. GZip, RAR5 Unix
and ZIP access/creation times previously returned UTC. ACE and DOS-based ARJ
times previously had `Kind` set to `Unspecified`. Check for `null` on missing
or invalid dates. ZIP NTFS and 7z creation/access times may now be available.

For timestamps that represent an instant, use `ToUniversalTime()` when comparing
values across time zones. DOS fields store only a wall clock. When writing,
GZip and ZIP now interpret `Unspecified` as local time. If an unspecified value
already contains UTC clock readings, use `DateTime.SpecifyKind(value, DateTimeKind.Utc)`
before writing. See [timestamp precision and migration](TIMESTAMPS.md#writing-and-upgrading).

### Directory imports

`AddAllFromDirectory`, `WriteAll` and their async equivalents include matching
empty directories. Remove any code that adds the same directory after importing
it. A `WriteAll` filter must now handle directory paths too. See
[selection and duplicate handling](API.md#empty-directories).

### TAR metadata

`TarEntry.UserID` has been renamed to `UserId`. `Mode`, `UserId`, and `GroupId`
now return `long?` rather than `long`. Handle `null` as unspecified, or use
`entry.UserId ?? 0` (and the same pattern for the other properties) if your
application depends on the old zero fallback. A stored zero is an explicit value.

`TarArchive.SaveTo` and `SaveToAsync` now preserve existing symbolic and hard
links. Check the [TAR save rules](TAR_SPEC.md#metadata-surface) if you remove
or replace a hard link target or use USTAR with long link names.

### TAR source streams

`TarArchive.AddEntry` and `AddEntryAsync` use the full source length when
`size` is omitted or zero. To add an empty file, provide an empty stream.
Direct `TarWriter` calls start at the current position. Rewind first or pass
the remaining byte count. A short source throws `ArchiveOperationException`.
The writer checks seekable sources with a known length before writing the
header. If the source ends early during copying, discard the output and start again.
See [writing part of a stream](USAGE.md#write-a-tar-entry-from-the-current-position).

### Concatenated streams

- Standalone GZip exposes a single entry with the combined output. Avoid
  allocating based on `Entry.Size`: the final trailer describes only the
  last member. Reading to the end can wait for the input to close. The
  built-in DEFLATE decoder replaces `SystemDeflateCompressionProvider` for
  this path. See [provider and checksum limits](FORMATS.md#gzip-members).
- `XZStream` reads concatenated XZ streams. If your protocol stores separate
  messages back to back, bound the input to one message. Compressed TAR
  readers can follow [GZip, BZip2 and XZ boundaries](FORMATS.md#compressed-tar-streams)
  within a single TAR archive.

### 7z metadata limits

Reading 7z metadata can now throw `InvalidFormatException` when you first
enumerate entries. `ReaderOptions.MaxSevenZipEntries` defaults to 250,000,
including directories and empty files. `MaxSevenZipDecodedMetadataBytes`
defaults to 256 MiB across the encoded header and additional metadata streams.
For trusted archives that exceed either limit, [set the corresponding option
when opening the archive](USAGE.md#limit-7z-entries). These limits are separate
from [extraction output limits](#extraction-output-limits).

### Truncated TAR entries and reader failures

This section also applies to [truncated entries of other formats](#truncated-entries-of-other-formats).

In 0.50.12, a TAR entry could return fewer bytes than its header declared
without reporting an error. In 0.51, reading or skipping the entry throws
`IncompleteArchiveException` if the source ends early. For compressed TAR
files, the decoder may report its own error first.

A nonzero TAR entry header with a bad checksum now raises
`IncompleteArchiveException` during enumeration. Previously, the listing could
end silently at that header. This also affects archives with stray nonzero
padding in place of an end block. An all-zero block or EOF at a block
boundary still ends the archive normally. See [TAR reader behavior](TAR_SPEC.md#reader-behavior).

Handle errors around the entire `using` or `await using` block. Disposing a
partially read entry can uncover truncation while skipping the remaining data.
If the decoder has already reported an unrecoverable failure, disposal skips
the retry and preserves the original error.

Discard partial output. After disposing a forward-only reader's entry stream,
check `reader.Cancelled` before continuing. If it is `true`, stop reading:
advancing throws `ReaderCancelledException`. A checksum failure in a non-solid
RAR can leave the reader usable when it has fully consumed the entry.

### Listing a damaged archive again

If listing the entries of an archive fails, listing them again on the same object
now throws the same error. Before, the second listing ended without an error and
looked complete, although entries were missing. This applies to `Entries`,
`EntriesAsync` and members that use them, such as `TotalSize`. Open the archive
again to retry after a temporary error.

### Truncated entries of other formats

Reading a ZIP, RAR, ARJ, ACE, ARC or flat GZip entry whose data ends early now throws
`IncompleteArchiveException`, also with `CheckCrc = false`. Before, forward-only ZIP entries with a data
descriptor returned the available bytes and then the end of the stream. Other
entries did the same when the CRC check was off, and reported a CRC mismatch
when it was on. A truncated RAR entry could even return its full size with wrong
bytes. ZIP and RAR decoders that already failed on truncated input now throw
this exception instead of `InvalidFormatException` or `ArchiveOperationException`.
Truncation of a flat [`.Z` file](FORMATS.md#truncated-lzw-files) cannot be detected.

Moving a forward-only reader past an unread entry now reports truncation too.
Before, ARJ, ACE, ARC and RAR readers ended without an error and left out the
remaining entries. To list a damaged archive as far as possible, catch the
exception and keep the entries already returned.

After a read fails with any `SharpCompressException`, disposing the reader's
entry stream no longer decodes the entry again. Code that caught a second
exception from disposal now sees only the first one.

### Entry checksum validation

`ReaderOptions.CheckCrc` replaces `ExtractionOptions.CheckCrc` and defaults
to `true`. Remove `CheckCrc = true` from extraction options. To opt out,
set `CheckCrc = false` when opening the archive or reader:

```csharp
using var archive = ArchiveFactory.OpenArchive(path, new ReaderOptions { CheckCrc = false });
archive.WriteToDirectory(destination);
```

The setting applies to all entries opened through that instance. Full reads
through `OpenEntryStream`, `WriteTo`, `WriteEntryTo` and their async variants
can now report a checksum mismatch even without extraction options. Read to
EOF to complete validation. Disposing a partially read reader entry skips
optional validation of its unread tail, including for RAR. Authentication
and required decoder checks still run. See [entry checksums](API.md#entry-checksums).

Encrypted RAR 2.9–4.x entries now participate in CRC validation. A wrong
password for a stored file can surface as `InvalidFormatException` at the end
of the read. Discard output if validation fails. Encrypted RAR5 entries still
skip [payload checksum validation](API.md#rar-entry-integrity).

### Custom options implementations

`IReaderOptions` and `IWriterOptions` now inherit `IParallelismOptions`. Custom
implementations must provide:

```csharp
public bool EnableParallelism { get; set; }
```

### Stream stack API

`SharpCompress.IO.StreamStackExtensions.GetRootStream()` has been removed.
Keep a reference to the original stream if you need to access it later.
`IStreamStack.BaseStream()` still returns the immediate underlying stream, and
`GetStream<T>()` still finds an underlying stream of a specific type.

## Deprecated APIs

These `ArchiveFactory` methods remain available but emit obsolete warnings:

| Existing API | Replacement |
| --- | --- |
| `IsArchive(...)` and `IsArchiveAsync(...)` | `ArchiveDetector.IsArchive(...)` and `IsArchiveAsync(...)` |
| `FindFactory<T>(...)` | `ArchiveDetector.FindFactory<T>(...)` |
| `WriteToDirectory(...)` | `SharpCompress.Archives.ArchiveExtractor.WriteToDirectory(...)` |

`ArchiveFactory.OpenArchive`, `OpenAsyncArchive`, `CreateArchive`, and
`GetFileParts` retain their signatures.

## Added APIs and capabilities

### Microsoft Cabinet files

Use `ReaderFactory.OpenReader` or `OpenAsyncReader` for `.cab` files, including
non-seekable input. `CabReader` extracts stored and MSZIP files from a single
cabinet. LZX and Quantum entries can be listed only. See [CAB limitations and
temporary storage](FORMATS.md#cab-format-notes).

### Extraction output limits

Full-path extraction now throws `ExtractionException` for entries nested more
than 64 directory levels below the destination. For trusted archives with
deeper paths, increase `ExtractionOptions.MaxDirectoryDepth` or set it to
`null` to restore the previous unlimited behavior.

`ExtractionOptions.MaxEntryBytes` and `MaxTotalBytes` are nullable `long`
properties limiting output per entry and per extraction call. They apply to
archive and reader extraction methods that accept `ExtractionOptions`. Both
default to `null` (unlimited). Exceeding a limit throws `ExtractionException`
and can leave partial output.

### ZIP encryption

`ZipWriterOptions.Password` enables WinZip AES-256 encryption of file contents.
`ZipWriterOptions.EncryptionType` also supports AES-128 and traditional PKWARE
encryption. File names remain visible.

### 7z encryption

`SevenZipWriterOptions.Password` enables AES encryption of file data. Empty
files have no data stream to encrypt.
`SevenZipWriterOptions.EncryptHeader` also encrypts archive metadata and requires
a password.

### Optional parallelism

`ReaderOptions.EnableParallelism` and `WithEnableParallelism(...)` opt into
supported parallel operations, including 7z LZMA2 decoding and forward-only
WinZip AES key derivation.

`ReaderOptions.MaxSevenZipParallelFolderBytes` limits temporary storage per
parallel 7z folder decode to 256 MiB by default. Larger folders decode
sequentially. Set it to zero to disable parallel 7z folder decoding.

`WriterOptions.EnableParallelism` and `WithEnableParallelism(...)` are also
available. The writer setting currently has no effect.

### Streams and async operations

- `ZlibStream` accepts `leaveOpen: true` after the compression level. Dispose
  the wrapper to finish compression before reusing the underlying stream.
- `LZipStream.Create` and `CreateAsync` accept a compression dictionary size
  from 4 KiB to 512 MiB. The default remains 104 KiB. Check the
  [decoder limit](FORMATS.md#lzip-format-notes) before choosing a large dictionary.
- `EntryStream`, `SharpCompressStream`, and `ZlibStream` support `DisposeAsync()`
  on all targets, including .NET Framework 4.8 and .NET Standard 2.0, where
  `System.IO.Stream` itself does not expose it.
- `XZStream` and `XZBlock` override `ReadAsync(Memory<byte>, ...)` on .NET 8
  and later.
- ZIP and TAR archive entries support `OpenEntryStreamAsync()` for newly added
  writable entries. The methods are now virtual on their archive entry types.

### Existing APIs with expanded behavior

- `ZipWriterOptions.UseZip64` and `ZipWriterEntryOptions.EnableZip64` now
  support non-seekable output using 64-bit data descriptors.
- Saving a `TarArchive` now preserves existing permissions and numeric
  owner/group IDs. See [TAR metadata](#tar-metadata) for link handling.
- Seekable [ZIP and ZIP64 archives with leading data](FORMATS.md#zip-format-notes)
  can open without `LookForHeader`. `ZipArchive.IsZipFile` and `IsZipFileAsync`
  now recognize these archives too. Forward-only readers still need the input
  positioned at the ZIP data.
- `ReaderOptions.LookForHeader` can search for embedded or self-extracting
  archives up to 4 MiB for RAR and 8 MiB for 7z. Searching beyond the start of a
  7z stream requires a seekable stream.
- `DictionarySizeLimits.ZStandard` now rejects unsupported values when assigned.
  The valid range is 1 KiB to 1 GiB in a 32-bit process and 1 KiB to 2 GiB in a
  64-bit process.

## Changes in the 0.50 patch releases

The `0.50.x` patch releases also added:

- `SharpCompress.Common.DictionarySizeLimits`, including process-wide
  decompression dictionary limits.
- `CryptographicException(string message, Exception inner)`.
- A writable-archive `EntriesAsync` override that reflects pending additions
  and removals.

See [API.md](API.md) and [RELEASE_NOTES.md](RELEASE_NOTES.md) for further
usage and compatibility details.
