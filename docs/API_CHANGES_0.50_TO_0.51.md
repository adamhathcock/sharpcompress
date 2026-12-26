# Migrating from SharpCompress 0.50 to 0.51

This guide covers the principal public API changes since 0.50.12. If you're
upgrading from 0.50.0, see [changes in the 0.50 patch releases](#changes-in-the-050-patch-releases).

## Breaking changes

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

### TAR metadata

`TarEntry.UserID` has been renamed to `UserId`. `Mode`, `UserId`, and `GroupId`
now return `long?` rather than `long`. Handle `null` as unspecified, or use
`entry.UserId ?? 0` (and the same pattern for the other properties) if your
application depends on the old zero fallback. A stored zero is an explicit value.

### Truncated TAR entries and reader failures

In 0.50.12, a TAR entry could return fewer bytes than its header declared
without reporting an error. In 0.51, reading or skipping the entry throws
`IncompleteArchiveException` if the source ends early. For compressed TAR
files, the decoder may report its own error first.

Handle errors around the entire `using` or `await using` block. Disposing a
partially read entry can uncover truncation while skipping the remaining data.
If the decoder has already reported an unrecoverable failure, disposal skips
the retry and preserves the original error.

Discard partial output. After disposing a forward-only reader's entry stream,
check `reader.Cancelled` before continuing. If it is `true`, stop reading:
advancing throws `ReaderCancelledException`. A checksum failure in a non-solid
RAR can leave the reader usable when it has fully consumed the entry.

### Custom options implementations

`IReaderOptions` and `IWriterOptions` now inherit `IParallelismOptions`. Custom
implementations must provide:

```csharp
public bool EnableParallelism { get; set; }
```

### Custom archive implementations

`IArchive` and `IAsyncArchive` now include the archive's base name. Custom
implementations must provide:

```csharp
public string? BaseName { get; }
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

### Extraction output limits

`ExtractionOptions.MaxEntryBytes` and `MaxTotalBytes` are nullable `long`
properties limiting output per entry and per extraction call. They apply to
archive and reader extraction methods that accept `ExtractionOptions`. Both
default to `null` (unlimited). Exceeding a limit throws `ExtractionException`
and can leave partial output.

### Archive base name

`IArchive.BaseName` and `IAsyncArchive.BaseName` return the archive's file name
without its extension and volume number, for example `some_file` for
`some_file.part1.rar`. The value is `null` when the archive was not opened from
a file.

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

`WriterOptions.EnableParallelism` and `WithEnableParallelism(...)` are also
available. The writer setting currently has no effect.

### Streams and async operations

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
  owner/group IDs.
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
