# API Quick Reference

Quick reference for commonly used SharpCompress APIs.

## Factory Methods

### Opening Archives

```csharp
// Auto-detect format
using (var reader = ReaderFactory.OpenReader(stream))
{
    // Works with Zip, Tar, GZip, Rar, etc. Reading 7Zip needs the Archive API
}

// Known format, with a password and fallback filename encoding
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var options = ReaderOptions.ForEncryptedArchive("password")
    .WithArchiveEncoding(new ArchiveEncoding { Default = Encoding.GetEncoding(932) });
using var archive = ZipArchive.OpenArchive("encrypted.zip", options);
```

```csharp
// Auto-detect and open with the Archive API
using (var archive = ArchiveFactory.OpenArchive("archive.zip"))
{
    foreach (var entry in archive.Entries)
    {
        Console.WriteLine(entry.Key);
    }
}

// Detect before opening (using SharpCompress.Detection)
if (ArchiveDetector.IsArchive("archive.zip", out var archiveType))
{
    Console.WriteLine($"Detected {archiveType}");
}

// Detect the format and choose an API without enumerating entries.
var detection = ArchiveDetector.DetectArchive("archive.tar.xz");
if (detection is not null)
{
    Console.WriteLine($"Container: {detection.ContainerType}");
    Console.WriteLine($"Outer compression: {detection.OuterCompressionType}");
    Console.WriteLine($"Supported APIs: {detection.SupportedApis}");
}

// InspectArchive parses complete archive metadata. It can be expensive for
// sequential formats such as TAR and compressed TAR.
var information = ArchiveInspector.InspectArchive("archive.zip");
if (information is not null)
{
    Console.WriteLine($"Entries: {information.EntryCount}");
    Console.WriteLine($"Solid streams: {information.SolidStreamCount}");
    Console.WriteLine($"Some ZIP entry sizes arrive after their data: {information.Zip?.HasEntriesWithDeferredSizes}");
}

var asyncInformation = await ArchiveInspector.InspectArchiveAsync("archive.zip", cancellationToken);

// Multi-volume archives
var parts = ArchiveFactory.GetFileParts("archive.part1.rar")
    .Select(path => new FileInfo(path))
    .ToArray();
using (var archive = ArchiveFactory.OpenArchive(parts))
{
    archive.WriteToDirectory(@"C:\output");
}
```

`DetectArchive` identifies the logical container, its outer compression wrapper, and whether the Archive and Reader APIs are available without enumerating entries. Compressed TAR wrappers such as `.tar.gz` and `.tar.xz` are identified as `ArchiveType.Tar` with an outer compression type and `ArchiveAccessMode.Reader`.

`InspectArchive` enumerates metadata and returns `ArchiveInformation`. It reports `Partial` status for missing volumes or encrypted headers without a password; malformed archives and incorrect passwords throw. ZIP-specific metadata is exposed through `ArchiveInformation.Zip`.

Detection and inspection entry points and result types are in the `SharpCompress.Detection` namespace.

`ArchiveDetector` also exposes `FindFactory<T>`, `IsArchive`, and `IsArchiveAsync`. `SharpCompress.Archives.ArchiveExtractor.WriteToDirectory(sourceArchive, destinationDirectory, options)` extracts an archive from a file path. The existing `ArchiveFactory` versions of these methods remain available for compatibility but are marked obsolete with warnings directing callers to the replacements. Opening, creating archives, and discovering file parts remain on `ArchiveFactory`.

The stream overloads of `DetectArchive` and `InspectArchive` preserve the supplied stream's position and leave it open, including when `ReaderOptions.LeaveStreamOpen` is `false`.

#### Migrating from `GetArchiveInformation`

| Removed API | Replacement |
| --- | --- |
| `GetArchiveInformation(...)` used only to identify a format | `ArchiveDetector.DetectArchive(...)` |
| `GetArchiveInformation(...)` used to enumerate archive details | `ArchiveInspector.InspectArchive(...)` |
| `GetArchiveInformationAsync(...)` | `ArchiveDetector.DetectArchiveAsync(...)` or `ArchiveInspector.InspectArchiveAsync(...)` |
| `Type` | `Detection.ContainerType` |
| `SupportsRandomAccess` | `Detection.SupportedApis.HasFlag(ArchiveAccessMode.Archive)` |
| `ZipDataDescriptorEntryCount` | `Zip.HasEntriesWithDeferredSizes` |
| `SolidStreamCount` | `SolidStreamCount` |

### Entry CRC metadata

`IEntry.Crc` is a `uint?`. A stored CRC of zero is valid. The value is `null`
when no CRC is available, including when a forward-only reader has not yet
reached the metadata. ARC reports CRC16; other supported CRCs fit in 32 bits.
Reading the property does not validate the payload. A format may verify other
integrity data even when `Crc` is `null`, such as RAR5 BLAKE2sp or WinZip AE-2
authentication.

For ZIP entries with a data descriptor, `ZipReader` can initially report
`Size` and `CompressedSize` as 0 and `Crc` as `null`. It reads the descriptor
when advancing to the next entry. Use `ZipArchive` to read available values
from the central directory before opening the entry.

### Entry checksums

`ReaderOptions.CheckCrc` defaults to `true` for both archive and reader APIs.
Read through EOF to complete validation. File extraction uses the same entry
streams, so each optional checksum is computed once. Skipping or disposing a
partially read entry does not verify the unread tail.

| Format | Optional payload check |
| --- | --- |
| ZIP | CRC32 when reliable metadata is available at stream open. A forward-only data descriptor may arrive too late. |
| 7z | Stored CRC32 for entries with data. |
| RAR | CRC32 or BLAKE2sp for unencrypted entries; CRC32 for encrypted RAR 2.9–4.x entries. |
| Standalone GZip | Member CRC32 and size with the built-in decoder. |
| ARC, ARJ, ACE | ARC CRC16, ARJ CRC32 or ACE CRC32 where supported. |
| TAR, LZW, CAB | No entry payload CRC. CAB verifies nonzero block checksums independently of `CheckCrc`. |

`CheckCrc = false` disables these optional checks. WinZip AES authentication,
header checks and decoder integrity checks, including compressed TAR wrappers,
remain independent.

### RAR Entry Integrity

RAR Archive and Reader entry streams validate CRC32 (or RAR5 BLAKE2sp when
present) on both synchronous and asynchronous extraction paths. Drain an entry
stream to the end to perform validation; a mismatch throws
`InvalidFormatException`. Entries without a checksum are extracted without
checksum validation. Disposing a partially read Archive entry stream does not
validate the unread payload. Reader entry streams normally drain unread data
on disposal (synchronous or asynchronous) unless the reader is cancelled.
The drain skips the optional checksum but can still report decoding errors.

For encrypted RAR 2.9–4.x entries, a CRC mismatch can indicate a wrong
password or damaged data. Read to EOF before accepting the output, especially
for stored files where decompression cannot detect a wrong password.
Encrypted RAR5 entries skip CRC32 and BLAKE2sp validation. A CRC does not
authenticate encrypted data.

### 7z Entry Integrity

7z Archive and Reader entry streams check the entry's stored CRC32 on both
synchronous and asynchronous paths, including `WriteTo` and `WriteEntryTo`
without extraction options. The check runs once the entry's declared size has
been read; a mismatch throws `InvalidFormatException`, or `CryptographicException`
for AES-encrypted entries (see [7z encrypted decoding errors](#7z-encrypted-decoding-errors)).
Entries without data or without a stored CRC are not checked. Partly read
entries are not checked, and neither are entries the reader skips or drains on
disposal. After a mismatch, disposing the entry stream does not throw again,
and a reader can continue with the next entry unless the entry is solid.
Set `ReaderOptions.CheckCrc = false` when opening the archive to turn the check off.

### RAR5 Archive Comments

`SharpCompress.Common.Rar.RarVolume.Comment` exposes UTF-8 archive comments, including encrypted comments when `ReaderOptions.Password` is supplied. Comments are loaded while entries are enumerated; the property can be `null` before enumeration or when no comment is present.

Stored (compression method 0) comments are supported up to 16 MiB of unpacked data; larger or unknown-size comments throw `InvalidFormatException`. Comments using other compression methods are skipped without affecting entry extraction.

Truncated encrypted comment data throws `InvalidFormatException` on both synchronous and asynchronous reads. RAR5 KDF counts above 24 are rejected with `CryptographicException` before deriving encryption keys.

```csharp
using var archive = RarArchive.OpenArchive(
    "encrypted.rar",
    ReaderOptions.ForFilePath.WithPassword("password")
);
foreach (var entry in archive.Entries)
{
    Console.WriteLine(entry.Key);
}
foreach (var volume in archive.Volumes.OfType<SharpCompress.Common.Rar.RarVolume>())
{
    Console.WriteLine(volume.Comment);
}
```

### Creating Archives

```csharp
// Stream files directly to a ZIP writer.
var options = WriterOptions.ForZip()
    .WithCompressionLevel(9)
    .WithLeaveStreamOpen(true);
using (var writer = WriterFactory.OpenWriter(stream, ArchiveType.Zip, options))
{
    writer.WriteAll(@"D:\source", "*", SearchOption.AllDirectories);
}
```

`WriterOptions.BufferSize` controls stream copy buffers used while writing archive entries. If it is not set, SharpCompress falls back to `Constants.BufferSize`.

`TarArchive.SaveTo` and `SaveToAsync` preserve existing symbolic and hard links
when possible, along with file/directory permission bits
(including zero permissions and special bits) and numeric owner/group IDs. Newly added
entries and public `TarWriter` writes default to mode `0777` and owner/group `0/0`.
USTAR output rejects owner/group IDs outside `0`–`2097151`; use GNU output for larger IDs.
See [Tar metadata handling](TAR_SPEC.md#metadata-surface) for compatibility details.

`ZipArchive.SaveTo` and `SaveToAsync` preserve the external attributes of existing entries
(including Unix permissions and symbolic links), entry comments, and the archive comment.
Set `ZipWriterOptions.ArchiveComment` to replace the archive comment, or to an empty
string to remove it.

`TarEntry.Mode`, `UserId`, and `GroupId` are `long?`: `null` means unspecified,
while zero is an explicit mode or owner/group ID. Newly added entries expose `null`
until saved and reopened; serialization supplies the defaults without changing the
in-memory properties.

**Breaking change:** `UserID` has been renamed to `UserId`, and these three properties
now return `long?` instead of `long`. Update property references and handle missing
values explicitly, for example `long userId = entry.UserId ?? 0;`.

---

## Archive API Methods

### Reading/Extracting

```csharp
using (var archive = ZipArchive.OpenArchive("file.zip"))
{
    var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && e.Key == "file.txt");
    entry?.WriteToFile("file.txt");
}

// Async extraction (requires IAsyncArchive)
await using (var asyncArchive = await ZipArchive.OpenAsyncArchive("file.zip", cancellationToken: cancellationToken))
{
    // Extract all entries asynchronously
    await asyncArchive.WriteToDirectoryAsync(
        @"C:\output",
        cancellationToken: cancellationToken
    );
}

// Open a specific entry stream asynchronously
await using (var asyncArchive = await ZipArchive.OpenAsyncArchive("file.zip", cancellationToken: cancellationToken))
{
    await foreach (var entry in asyncArchive.EntriesAsync.WithCancellation(cancellationToken))
    {
        if (!entry.IsDirectory && entry.Key == "report.csv")
        {
            await using var content = await entry.OpenEntryStreamAsync(cancellationToken);
            await content.CopyToAsync(outputStream, 81920, cancellationToken);
            break;
        }
    }
}
```

### Entry Properties

```csharp
foreach (var entry in archive.Entries)
{
    string? name = entry.Key;             // Entry name/path, if available
    long size = entry.Size;               // Uncompressed size
    long compressedSize = entry.CompressedSize;
    bool isDir = entry.IsDirectory;
    DateTime? modTime = entry.LastModifiedTime;
    CompressionType compression = entry.CompressionType;
}
```

`LastModifiedTime`, `CreatedTime`, `LastAccessedTime` and `ArchivedTime` return
local `DateTime` values or `null` when unavailable. ZIP prefers NTFS timestamps,
then Unix timestamps, then the DOS modification time. See the
[timestamp comparison](TIMESTAMPS.md) for precision, field availability and
changes to `DateTimeKind`.

### Creating Archives

```csharp
using (var archive = ZipArchive.CreateArchive())
{
    // Use a search pattern such as "*.txt" as the second argument to filter.
    archive.AddAllFromDirectory(@"C:\source");

    archive.SaveTo(outputStream, new ZipWriterOptions(CompressionType.Deflate)
    {
        CompressionLevel = 9,
        LeaveStreamOpen = true
    });
}
```

---

## Reader API Methods

### Forward-Only Reading

Choose one extraction method per entry. Dispose the stream returned by
`OpenEntryStream()` or `OpenEntryStreamAsync()` before advancing. Disposal
normally reads any remaining data and can report an error first encountered
while skipping it.

If a decoder reports an unrecoverable failure, disposal skips further decoding.
Check `reader.Cancelled` after disposing the entry. When it is `true`, the
next attempt to advance the reader throws `ReaderCancelledException`.
A RAR checksum failure can leave the reader usable when the packed and unpacked
data are fully consumed and the archive is non-solid. Discard the failed entry's
output even when the reader can advance.

```csharp
using (var stream = File.OpenRead("file.zip"))
using (var reader = ReaderFactory.OpenReader(stream))
{
    while (reader.MoveToNextEntry())
    {
        if (!reader.Entry.IsDirectory && reader.Entry.Key == "report.csv")
        {
            using var entryStream = reader.OpenEntryStream();
            entryStream.CopyTo(outputStream);
            break;
        }
    }
}

```

```csharp
// Async equivalent
using (var stream = File.OpenRead("file.zip"))
await using (var reader = await ReaderFactory.OpenAsyncReader(stream, cancellationToken: cancellationToken))
{
    while (await reader.MoveToNextEntryAsync(cancellationToken))
    {
        if (!reader.Entry.IsDirectory && reader.Entry.Key == "report.csv")
        {
            await using var entryStream = await reader.OpenEntryStreamAsync(cancellationToken);
            await entryStream.CopyToAsync(outputStream, 81920, cancellationToken);
            break;
        }
    }
}
```

---

## Writer API Methods

### Creating Archives (Streaming)

```csharp
using (var stream = File.Create("output.zip"))
using (var writer = WriterFactory.OpenWriter(stream, ArchiveType.Zip, WriterOptions.ForZip()))
{
    // Write single file
    using (var fileStream = File.OpenRead("source.txt"))
    {
        writer.Write("entry.txt", fileStream, DateTime.Now);
    }
    
    // Write directory
    writer.WriteAll("C:\\source", "*", SearchOption.AllDirectories);
}
```

```csharp
// Async variants: use OpenAsyncWriter to get IAsyncWriter
await using var stream = File.Create("output.zip");
await using var writer = await WriterFactory.OpenAsyncWriter(stream, ArchiveType.Zip, new WriterOptions(CompressionType.Deflate), cancellationToken);

using (var fileStream = File.OpenRead("source.txt"))
{
    await writer.WriteAsync("entry.txt", fileStream, DateTime.Now, cancellationToken);
}

await writer.WriteAllAsync("C:\\source", "*", SearchOption.AllDirectories, cancellationToken);
```

### TAR source size

`TarWriter.Write` and `WriteAsync` copy from the current position. By default
the header uses `source.Length`. Pass an explicit `size` for a non-seekable
stream or to copy a slice. A short source throws `ArchiveOperationException`.
If it was not seekable, discard the incomplete output. `TarArchive.AddEntry` and
`AddEntryAsync` require seekable input and saving starts at offset zero.
See [TAR file writing](TAR_SPEC.md#file-writing) for zero-size behavior.

### Empty directories

`AddAllFromDirectory`, `WriteAll` and their async variants add an entry for each
matching directory below the source that is empty on disk:

- Directories with content get no entry of their own, even if the search matches
  none of their files.
- The search pattern, `SearchOption` and `fileSearchFunc` select empty directories
  the same way they select files. `"*.txt"` therefore leaves out a directory named
  `empty`, and `fileSearchFunc` can receive the path of an empty directory.
- Directories that cannot be read are left out, because they are not known to be empty.
- `AddAllFromDirectory` skips an empty directory whose key is already in the archive.
  `WriteAll` does not track keys and writes it again.
- GZip cannot hold directories, so empty directories are skipped for it.

---

## Common Options

### File open options

`ReaderOptions`, `WriterOptions`, the format-specific writer options, and
`ExtractionOptions` expose a `FileOpenOptions` property that accepts a `SharpCompress.Common.FileOpenOptions`
record. These settings apply to paths and `FileInfo` objects. Supplied streams
keep their existing configuration and follow `LeaveStreamOpen`.

| Property | `ForReading` | `ForWriting` |
| --- | --- | --- |
| `Mode` | `Open` | `Create` |
| `Access` | `Read` | `Write` |
| `Share` | `Read` | `None` |
| `Options` | `None` | `None` |
| `BufferSize` | 4096 bytes | 4096 bytes |

Reading (including detection and additional volumes) requires `Open` and
`Read` or `ReadWrite` access. `DeleteOnClose` is rejected for inputs.
Writers and `SaveTo` require `Create`, `CreateNew` or `Truncate` and `Write`
or `ReadWrite` access. Opening a writer now truncates an existing destination
by default, even when the resulting archive is shorter. This happens at open
time; a later write failure can leave a partial file. These settings apply to
the destination archive, not files added as entries.

Extraction uses the writing defaults and always selects the mode from
`Overwrite` (`Create` when true, `CreateNew` when false). Async file operations
add `FileOptions.Asynchronous`. File buffering is independent of the copy
buffer configured on reader, writer and extraction options.

### Decompression dictionary limits

`SharpCompress.Common.DictionarySizeLimits` contains process-wide static size limits
in bytes. Set them once at application startup, not around individual requests:

```csharp
// Opt in only when trusted archives require larger dictionaries.
DictionarySizeLimits.Rar5 = 256L << 20;
```

| Static property | Default maximum |
| --- | --- |
| `Rar4` | 4 MiB (the RAR4 format maximum) |
| `Rar5` | 64 MiB |
| `Lzma` (raw LZMA, LZip, ZIP, 7z) | 64 MiB |
| `Lzma2` (retained history in XZ, 7z) | 64 MiB |
| `Ppmd` (ZIP, 7z, RAR models) | 64 MiB |
| `ZStandard` (streaming windows) | 128 MiB |

Limits are read directly by the shared codecs, so Archive, Reader, direct decoder,
sync, and async paths use the same settings. LZMA2 accepts dictionary declarations
up to 4 GiB minus one byte. The decoder retains at most the smaller of
`DictionarySizeLimits.Lzma2` and 1.5 GiB, checking the configured limit before
growing the dictionary.
No reader options or decoder overloads are needed. Settings require positive values;
invalid assignments throw `ArgumentOutOfRangeException` without changing the setting.
Oversized dictionaries throw `InvalidFormatException`; Zstandard reports
`ZstdException` with `ZSTD_error_frameParameter_windowTooLarge`. Zstandard's minimum
configurable window limit is 1 KiB, and its maximum is 1 GiB in a 32-bit process
or 2 GiB in a 64-bit process. Values outside that inclusive range are rejected
at assignment. Format and engine restrictions still apply.

These are dictionary/window or model limits, not total-memory, output-size, or
concurrency limits. Pool rounding and allocator overhead can increase actual memory.
PPMd I1 checks the model limit when setting `PpmdProperties.AllocatorSize` and
when opening an encoder or decoder. Reading or serializing these settings alone
does not allocate the dictionary. Each I1 decoder owns its dictionary and drops
its reference on disposal, even when decoders use the same settings. For
unencrypted ZIP entries, the built-in provider can reuse a cleared dictionary
after a decoder reaches its end marker and is disposed. An open ZIP archive
or reader can hold one idle dictionary of up to 16 MiB plus allocator metadata.
Reuse requires an exact size match. Disposing the archive or reader releases
that cache, including when `LeaveStreamOpen` is set. Sequential encoders can
reuse a dictionary through the same settings, as `ZipWriter` does.
Use separate settings for simultaneous encoders.

Fixed/bounded codecs retain their format-defined bounds. Custom providers must enforce their own
limits. Zstandard's one-shot `Unwrap` APIs retain their existing output-size bounds.

### ReaderOptions

Use preset properties and fluent helpers for common configurations:

```csharp
// External stream with password and custom encoding
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var options = ReaderOptions.ForExternalStream
    .WithPassword("password")
    .WithArchiveEncoding(new ArchiveEncoding { Default = Encoding.GetEncoding(932) });

using (var archive = ZipArchive.OpenArchive(stream, options))
{
    // ...
}

// Open-time presets
var external = ReaderOptions.ForExternalStream;
var owned = ReaderOptions.ForFilePath;
var encrypted = ReaderOptions.ForEncryptedArchive("password");
var encoded = ReaderOptions.ForEncoding(new ArchiveEncoding { Default = Encoding.UTF8 });
var sfx = ReaderOptions.ForSelfExtractingArchive("password");

// Faster detection when the container is known
var hinted = ReaderOptions.ForExternalStream.WithExtensionHint("tar.gz");
// For ArchiveFactory: verify the 7z signature before trying other format probes.
var hintedSevenZip = ReaderOptions.ForExternalStream.WithExtensionHint("7z");

// Override the rewind buffer for a non-seekable stream with a large detection probe
var buffered = ReaderOptions.ForExternalStream.WithRewindableBufferSize(1_048_576);

// Opt in to parallel 7z LZMA2 decoding of a solid folder and, after 0.51, to parallel ZIP
// extraction to a directory; the default is sequential
var parallel = ReaderOptions.ForExternalStream.WithEnableParallelism(true);

// Extraction presets
var safeOptions = ExtractionOptions.SafeExtract;  // No overwrite
var flatOptions = ExtractionOptions.FlatExtract;  // No directory structure
var metadataOptions = ExtractionOptions.PreserveMetadata; // Keep timestamps and attributes

// Tune extraction copy buffering
var extractionOptions = new ExtractionOptions
{
    BufferSize = 131072,
};

// ReaderFactory.OpenReader and ArchiveFactory.OpenArchive without options:
// - file path / FileInfo overloads use LeaveStreamOpen = false
// - stream overloads use LeaveStreamOpen = true
```

`LookForHeader` searches for embedded RAR signatures up to 4 MiB from the starting
position and 7z signatures up to 8 MiB on seekable streams. For non-seekable reader
auto-detection with `LookForHeader` enabled, leave `RewindableBufferSize` unset to
use the larger default. If you set it explicitly, it must cover the RAR prefix
and signature. The [seekable ZIP prefix handling](FORMATS.md#zip-format-notes)
is independent of `LookForHeader`.

Alternative: traditional object initializer:

```csharp
var options = new ReaderOptions
{
    Password = "password",
    LeaveStreamOpen = true,
    ArchiveEncoding = new ArchiveEncoding { Default = Encoding.UTF8 },
    ExtensionHint = "zip",
    DisableCheckIncomplete = false,
    BufferSize = 81920,
    RewindableBufferSize = 1_048_576,
    MaxSevenZipEntries = 250_000, // Includes directories and empty files; zero permits only empty 7z archives.
    MaxSevenZipDecodedMetadataBytes = 256L << 20, // 256 MiB across the encoded header and additional metadata streams.
    MaxSevenZipParallelFolderBytes = 256L << 20, // 256 MiB per temporary file for parallel 7z decoding.
    CheckCrc = true, // Default: validate available entry checksums.
    EnableParallelism = false,
};

var extractionOptions = new ExtractionOptions
{
    ExtractFullPath = true,
    Overwrite = true,
    BufferSize = 131072,
};
```

### WriterOptions

Factory methods provide a clean, discoverable way to create writer options:

```csharp
// Factory methods for common archive types
var zipOptions = WriterOptions.ForZip()                           // ZIP with Deflate
    .WithCompressionLevel(9)                                      // 0-9 for Deflate
    .WithLeaveStreamOpen(false);                                  // Close stream when done

var tarOptions = WriterOptions.ForTar(CompressionType.GZip)       // TAR with GZip
    .WithLeaveStreamOpen(false);

var gzipOptions = WriterOptions.ForGZip()                         // GZip file
    .WithCompressionLevel(6);

using var writer = WriterFactory.OpenWriter(outputStream, ArchiveType.Zip, zipOptions);
```

Use typed writer options when a format exposes extra settings:

`WriterFactory.OpenWriter` and `WriterFactory.OpenAsyncWriter` accept `ZipWriterOptions`
through `IWriterOptions`. `UseZip64` supports both seekable and non-seekable output;
non-seekable entries use 64-bit data descriptors, even when their final sizes are small.
Enable it before writing an entry whose compressed or uncompressed size may reach 4 GiB.

`ZipWriterOptions.Password` encrypts file contents for `ZipWriter`, the writer factories,
and `ZipArchive.SaveTo` / `SaveToAsync`. The default is `null` (unencrypted).
`EncryptionType` uses `SharpCompress.Common.Zip.ZipEncryptionType`:

| Value | Behavior |
| --- | --- |
| `None` (default) | Unencrypted without a password; selects `Aes256` with a password |
| `Aes256` / `Aes128` | WinZip AES (AE-2) with the selected key size |
| `PkwareTraditional` | Legacy ZipCrypto for compatibility with older tools |

Empty passwords and explicit encryption methods without a password are rejected.
Writing encrypted LZMA entries is unsupported. See [writing a password-protected ZIP](USAGE.md#write-a-password-protected-zip).

```csharp
// ZIP archive-level options
var zipWriterOptions = new ZipWriterOptions(CompressionType.Deflate)
{
    ArchiveComment = "Created by SharpCompress",
    UseZip64 = true,
    CompressionLevel = 9,
};

// ZIP per-entry options
using (var writer = new ZipWriter(outputStream, zipWriterOptions))
using (var source = File.OpenRead("source.txt"))
{
    writer.Write("entry.txt", source, new ZipWriterEntryOptions
    {
        CompressionType = CompressionType.ZStandard,
        CompressionLevel = 3,
        EntryComment = "per-entry comment",
        ModificationDateTime = DateTime.UtcNow,
        EnableZip64 = true,
    });
}

// TAR-specific options
var tarOptions = new TarWriterOptions(CompressionType.GZip, finalizeArchiveOnClose: true)
{
    HeaderFormat = TarHeaderWriteFormat.GNU_TAR_LONG_LINK,
};

// GZip-specific options
var gzipOptions = new GZipWriterOptions(compressionLevel: 9);

// 7z writing requires a seekable output stream and writes non-solid archives
var sevenZipOptions = new SevenZipWriterOptions(CompressionType.LZMA2)
{
    CompressHeader = true,
    LzmaProperties = new LzmaEncoderProperties(),
};
```

Alternative: traditional constructor with object initializer:

```csharp
var options = new WriterOptions(CompressionType.Deflate)
{
    CompressionLevel = 9,
    LeaveStreamOpen = true,
};
using var writer = WriterFactory.OpenWriter(outputStream, ArchiveType.Zip, options);
```

`WriterOptions.EnableParallelism` (also available on `ZipWriterOptions`, `TarWriterOptions`, `GZipWriterOptions`, and `SevenZipWriterOptions`) opts in to a format's optional parallel encode. No writer currently implements parallel encoding, so this is a no-op today; it is reserved for future use and mirrors `ReaderOptions.EnableParallelism`.

### Extraction behavior

`ZipArchiveEntry.OpenEntryStreamAsync` and `TarArchiveEntry.OpenEntryStreamAsync` are virtual and support newly added writable entries as well as entries read from an archive. Opening a new writable entry checks cancellation, rewinds its supplied stream, and returns a non-owning wrapper. Disposing that wrapper leaves the supplied stream open; archive disposal follows the entry's `closeStream` setting.

#### Parallel extraction (after 0.51)

This is not part of 0.51, where the option does not affect ZIP extraction to a directory.

With `ReaderOptions.EnableParallelism`, `WriteToDirectory` and `WriteToDirectoryAsync`
extract the entries of a ZIP archive at the same time. For a 7z archive they
extract its folders at the same time. A folder is one compressed stream, and its entries are
extracted in order. All of these must be true. Otherwise extraction is sequential:

- The target is .NET 8 or later and there is more than one processor.
- The archive is one file, opened by path or from a `FileStream`.
- A ZIP archive has at least two files, and no entries added since it was opened.
- A 7z archive has at least two folders. If it has one, only its LZMA2 blocks can be decoded
  in parallel.
- No two entries have the same destination, ignoring case.

Parallel extraction differs from sequential extraction in these ways:

- All paths are checked and all directories are created before the first file is written.
- `IProgress<ProgressReport>` is called on worker threads, one call at a time, in the
  order in which files are completed.
- After an error no new entry or folder is started, but later entries can already be on disk.
  If several entries fail, the error of the earliest one in the archive is thrown.
- Custom compression providers must support use from several threads.
- The sync 7z method calls `IProgress<ProgressReport>`. It does not when extraction is sequential.

`MaxEntryBytes` and `MaxTotalBytes` apply in the same way.

`ArchiveInformation.SupportsParallelExtraction` tells you if `EnableParallelism` can help with
an archive. It uses only the archive metadata:

| Value | Archives |
| --- | --- |
| `ParallelExtractionSupport.Yes` | ZIP in one file, and 7z in one file with at least two folders. |
| `ParallelExtractionSupport.Maybe` | 7z in one file, with one folder that uses only LZMA2 (no filter or encryption). The folder is decoded in parallel if its data has more than one independent block. |
| `ParallelExtractionSupport.No` | All others, and all archives on targets before .NET 8. |
| `null` | Unknown: 7z with encrypted headers, inspected without a password. |

```csharp
var information = ArchiveInspector.InspectArchive("archive.7z");
var options = ReaderOptions.ForFilePath with
{
    EnableParallelism =
        information?.SupportsParallelExtraction
            is ParallelExtractionSupport.Yes or ParallelExtractionSupport.Maybe,
};
```

The value does not depend on how you open the archive. Extraction is still sequential if the
input is not a file, or if two entries have the same destination.

`EnableParallelism` also applies to the async 7z methods. In 0.51 it affects only the sync ones.
The first read of a folder decodes the whole folder to a temporary file, so opening an entry
can take longer than in sequential decoding. Extracting several such folders at the same time
also needs temporary disk space for each open folder.

```csharp
var options = new ExtractionOptions
{
    ExtractFullPath = true,                         // Recreate directory structure
    Overwrite = true,                               // Overwrite existing files
    PreserveFileTime = true,                        // Keep original timestamps
};

using (var archive = ZipArchive.OpenArchive("file.zip"))
{
    archive.WriteToDirectory(@"C:\output", options);
}
```

Configure [entry checksums](#entry-checksums) on `ReaderOptions` when opening the archive or reader.

For compressed TAR, the final `MoveToNextEntry` or `MoveToNextEntryAsync` can
report a wrapper integrity error. See [compressed TAR extraction](USAGE.md#extract-a-compressed-tar-archive)
for supported wrappers, the trailing padding limit, and early disposal behavior.

`ExtractionOptions.MaxDirectoryDepth` defaults to 64 when extracting with `ExtractFullPath`. It counts normalized directory levels below the destination, excluding the file name. For example, `a/b/file.txt` and `a/b/` both have depth 2. Zero permits only root files. Exceeding the limit throws `ExtractionException` before creating directories for that entry. Set a higher limit or use `null` for unlimited depth when handling trusted archives. Flat extraction ignores this option.

Set `MaxEntryBytes` to cap each entry's output and `MaxTotalBytes` to cap the combined output of a single extraction call. These options apply to sync and async archive and reader extraction methods that accept `ExtractionOptions`, including archive-entry `WriteTo` overloads that write to a stream. Both accept non-negative byte counts and default to `null` (unlimited). A limit of zero permits empty entries.

The limits count payload bytes actually copied, not archive-reported sizes. Exceeding a limit throws `ExtractionException` before writing beyond it. Extraction is not rolled back: completed files and a partial file may remain. A forward-only reader is cancelled on a limit failure and cannot continue. Limits do not cap the number of files, decoder memory, or disk space used by filesystem metadata.

Parallel 7z LZMA2 decoding can buffer a whole folder (potentially several entries) in a temporary file before extraction counts any output. `ReaderOptions.MaxSevenZipParallelFolderBytes` controls this separately. It accepts non-negative byte counts and defaults to 256 MiB per folder. Larger folders decode sequentially. Zero disables parallel folder decoding without affecting other formats.

WinZip AES authentication is always checked, including when `CheckCrc` is disabled. Complete or dispose entry streams to verify authentication; plaintext returned before completion must not be treated as authenticated. Invalid authentication tags throw `InvalidFormatException`, and missing ciphertext or tag bytes throw `IncompleteArchiveException`.

7z AES key derivation accepts iteration exponents 0 through 24 and the special `0x3F` direct-key mode. Larger iteration exponents throw `NotSupportedException` before key derivation, including when salt and IV are absent.

When using `SymbolicLinkHandler`, directory extraction rejects link targets outside the extraction root and never follows symbolic links or reparse points while extracting later entries. Leading `..` segments are allowed if the target stays inside the root. A `..` after a named component (for example, `lib/../file`) is rejected because that component could be a symbolic link.

The handler itself remains trusted application code. Single-file methods such as `WriteToFile` and `WriteEntryToFile` pass the target directly to the handler. When using those methods, validate the target in your handler before creating a link.

### Options matrix

```text
ReaderOptions: open-time behavior (password, encoding, stream ownership)
ExtractionOptions: extract-time behavior (overwrite, paths, timestamps, attributes, symlinks, output limits)
WriterOptions: write-time behavior (compression type/level, encoding, stream ownership)
ZipWriterEntryOptions: per-entry ZIP overrides (compression, level, timestamps, comments, zip64)
```

### Compression Providers

`ReaderOptions.Providers` and `WriterOptions.Providers` default to
`CompressionProviderRegistry.Default`. Configure a registry per operation
to replace individual codecs. For example, to write a `.tar.gz` using the
system GZip provider:

```csharp
var registry = CompressionProviderRegistry.Default.With(new SystemGZipCompressionProvider());
var writerOptions = WriterOptions.ForTar(CompressionType.GZip).WithProviders(registry);
using var output = File.Create("files.tar.gz");
using var writer = WriterFactory.OpenWriter(output, ArchiveType.Tar, writerOptions);
writer.WriteAll(@"D:\source", "*", SearchOption.AllDirectories);
```

The Archive and Reader APIs request DEFLATE for standalone `.gz` files.
SharpCompress substitutes its built-in decoder for `SystemDeflateCompressionProvider`
to read [concatenated GZip members](FORMATS.md#gzip-members) on both seekable
and forward-only streams. Other custom DEFLATE providers may stop at the first member.

Registry API summary:

```text
CompressionProviderRegistry.Default: built-in provider registry
CompressionProviderRegistry.Empty: empty registry, primarily useful for tests
With(provider): returns a new registry with that provider added or replaced
GetProvider(type): returns the registered ICompressionProvider, or null
CreateCompressStream(...): creates a compression stream or throws if unsupported
CreateDecompressStream(...): creates a decompression stream or throws if unsupported
CreateCompressStreamAsync(...): async stream creation counterpart
CreateDecompressStreamAsync(...): async stream creation counterpart
GetCompressingProvider(type): returns ICompressionProviderHooks when available
```

`ICompressionProvider` implementations declare their `CompressionType`, whether they support compression/decompression, and create sync/async streams. For simple providers, derive from `CompressionProviderBase`; it supplies default async implementations that delegate to the synchronous methods. For read-only codecs, derive from `DecompressionOnlyProviderBase`.

```csharp
using GZipStream = System.IO.Compression.GZipStream;
using CompressionMode = System.IO.Compression.CompressionMode;

public sealed class CustomGZipProvider : CompressionProviderBase
{
    public override CompressionType CompressionType => CompressionType.GZip;
    public override bool SupportsCompression => true;
    public override bool SupportsDecompression => true;

    public override Stream CreateCompressStream(Stream destination, int compressionLevel) =>
        new GZipStream(destination, CompressionMode.Compress, leaveOpen: false);

    public override Stream CreateDecompressStream(Stream source) =>
        new GZipStream(source, CompressionMode.Decompress, leaveOpen: false);
}
```

`CompressionContext` carries metadata that providers may need when creating streams, including `InputSize`, `OutputSize`, `Properties`, `CanSeek`, `FormatOptions`, and `ReaderOptions`. Use `CompressionContext.FromStream(stream)` to populate stream-derived values, `WithReaderOptions(...)` to attach reader metadata, and `ResolveArchiveEncoding()` to get the archive header encoding from the context.

When a format needs additional initialization/finalization data (LZMA, PPMd, etc.) the registry exposes `GetCompressingProvider` which returns the `ICompressionProviderHooks` contract; the rest of the API continues to flow through `Providers`, including pre/properties/post compression hook data.

---

## Compression Types

### Available Compressions

See the [support matrix](FORMATS.md#supported-format-table) for each format's
read and write methods. The enum also includes read-only codecs and filters.

```text
CompressionType.None       // No compression (store)
CompressionType.GZip       // GZip wrapper/combined tar compression
CompressionType.Deflate    // DEFLATE (default for ZIP/GZip)
CompressionType.Deflate64  // Deflate64
CompressionType.BZip2      // BZip2
CompressionType.LZMA       // LZMA (for 7Zip, LZip, XZ)
CompressionType.LZMA2      // LZMA2 (for 7Zip/XZ)
CompressionType.BCJ        // 7Zip branch converter filter
CompressionType.BCJ2       // 7Zip branch converter filter
CompressionType.LZip       // LZip wrapper/combined tar compression
CompressionType.Xz         // XZ wrapper/combined tar compression
CompressionType.PPMd       // PPMd (for ZIP)
CompressionType.Rar        // RAR compression (read-only)
CompressionType.Lzw        // LZW, including .Z/tar.Z reading
CompressionType.Shrink     // ZIP shrink (read-only)
CompressionType.Reduce1    // ZIP reduce methods (read-only)
CompressionType.Reduce2
CompressionType.Reduce3
CompressionType.Reduce4
CompressionType.Explode    // ZIP implode/explode (read-only)
CompressionType.Squeezed   // ARC/ARJ legacy compression (read-only)
CompressionType.Packed     // ARC legacy compression (read-only)
CompressionType.Crunched   // ARC legacy compression (read-only)
CompressionType.Squashed   // Legacy compression (read-only)
CompressionType.Crushed    // Legacy compression (read-only)
CompressionType.Distilled  // Legacy compression (read-only)
CompressionType.ZStandard  // ZStandard
CompressionType.ArjLZ77    // ARJ compression (read-only)
CompressionType.AceLZ77    // ACE compression (read-only)
CompressionType.Unknown
```

### Archive Types

```text
ArchiveType.Zip
ArchiveType.Tar
ArchiveType.GZip
ArchiveType.Rar
ArchiveType.SevenZip
ArchiveType.Arc
ArchiveType.Arj
ArchiveType.Ace
ArchiveType.Lzw
ArchiveType.Cab
```

---

## Patterns & Examples

### Extract with Error Handling

```csharp
try
{
    using (var archive = ZipArchive.OpenArchive("archive.zip", 
        ReaderOptions.ForEncryptedArchive("password")))
    {
        archive.WriteToDirectory(@"C:\output");
    }
}
catch (CryptographicException)
{
    Console.WriteLine("Password required");
}
catch (ArchiveException)
{
    Console.WriteLine("Archive is invalid");
}
catch (SharpCompressException ex)
{
    Console.WriteLine($"Error: {ex.Message}");
}
```

### Extract with Progress

```csharp
var progress = new Progress<ProgressReport>(report =>
{
    Console.WriteLine($"Extracting {report.EntryPath}: {report.PercentComplete}%");
});

var options = ReaderOptions.ForFilePath.WithProgress(progress);
using (var archive = ZipArchive.OpenArchive("archive.zip", options))
{
    archive.WriteToDirectory(@"C:\output");
}
```

### Async Extract with Cancellation

Async archive and reader/writer operations dispose SharpCompress resources asynchronously on every target, including .NET Framework 4.8 and .NET Standard 2.0. `SharpCompressStream.DisposeAsync()` and `ZlibStream.DisposeAsync()` are available on every target; stream wrappers forward disposal to runtime `IAsyncDisposable` implementations where available, falling back to synchronous disposal only for streams that do not support it.

```csharp
using var cts = new CancellationTokenSource();
cts.CancelAfter(TimeSpan.FromMinutes(5));

try
{
    await using (var archive = await ZipArchive.OpenAsyncArchive("archive.zip", cancellationToken: cts.Token))
    {
        await archive.WriteToDirectoryAsync(
            @"C:\output",
            cancellationToken: cts.Token
        );
    }
}
catch (OperationCanceledException)
{
    Console.WriteLine("Extraction cancelled");
}
```

### Create with Custom Compression

```csharp
using (var archive = ZipArchive.CreateArchive())
{
    archive.AddAllFromDirectory(@"D:\source");
    
    // Fastest
    archive.SaveTo("fast.zip", new ZipWriterOptions(CompressionType.Deflate)
    {
        CompressionLevel = 1
    });
    
    // Balanced (default)
    archive.SaveTo("normal.zip", new ZipWriterOptions(CompressionType.Deflate));
    
    // Best compression
    archive.SaveTo("best.zip", new ZipWriterOptions(CompressionType.Deflate)
    {
        CompressionLevel = 9
    });
}
```

### Stream Processing (No File I/O)

```csharp
using (var outputStream = new MemoryStream())
using (var archive = ZipArchive.CreateArchive())
{
    // Saving rewinds the source, so keep it open until SaveTo returns.
    using var contentStream = new MemoryStream(Encoding.UTF8.GetBytes("Hello"));
    archive.AddEntry("file.txt", contentStream);
    archive.SaveTo(outputStream, new ZipWriterOptions(CompressionType.Deflate));
    
    // Get bytes
    byte[] archiveBytes = outputStream.ToArray();
}
```

### Non-disposing streams

`SharpCompressStream.CreateNonDisposing(stream)` forwards `WriteByte` directly
to the destination's `WriteByte` implementation and leaves the destination
open when the wrapper is disposed.

### Buffered Forward-Only Streams

`ReaderFactory` handles replay during detection. For a caller-owned
non-seekable stream, use `RewindableBufferSize` if a probe needs more space:

```csharp
var options = ReaderOptions.ForExternalStream.WithRewindableBufferSize(2 * 1024 * 1024);
using var reader = ReaderFactory.OpenReader(rawStream, options);
reader.WriteAllToDirectory(@"C:\output");
```

### Extract Specific Files

```csharp
using (var archive = ZipArchive.OpenArchive("archive.zip"))
{
    var filesToExtract = new[] { "file1.txt", "file2.txt" };
    
    foreach (var entry in archive.Entries.Where(e => filesToExtract.Contains(e.Key)))
    {
        entry.WriteToFile(@"C:\output\" + entry.Key);
    }
}
```

### List Archive Contents

```csharp
using (var archive = ZipArchive.OpenArchive("archive.zip"))
{
    foreach (var entry in archive.Entries)
    {
        if (entry.IsDirectory)
            Console.WriteLine($"[DIR]  {entry.Key}");
        else
            Console.WriteLine($"[FILE] {entry.Key} ({entry.Size} bytes)");
    }
}
```

---

## Common Mistakes

### ✗ Wrong - Stream not disposed

```csharp
var stream = File.OpenRead("archive.zip");
var archive = ZipArchive.OpenArchive(stream);
archive.WriteToDirectory(@"C:\output");
// stream not disposed - leaked resource
```

### ✓ Correct - Using blocks

```csharp
using (var stream = File.OpenRead("archive.zip"))
using (var archive = ZipArchive.OpenArchive(stream))
{
    archive.WriteToDirectory(@"C:\output");
}
// Both properly disposed
```

### Avoid unnecessary entry lists

`archive.Entries.ToList()` materializes entry references. Payloads are
decoded when read. For a single sequential pass over a supported format,
use a reader to avoid retaining an entry list.

```csharp
// Streaming iteration
using (var stream = File.OpenRead("large.zip"))
using (var reader = ReaderFactory.OpenReader(stream))
{
    while (reader.MoveToNextEntry())
    {
        reader.WriteEntryToDirectory(@"C:\output");
    }
}
```

---

## Low-Level XZ Memory Reads

On .NET 8 and later, `SharpCompress.Compressors.Xz.XZStream` and `XZBlock`
override `ReadAsync(Memory<byte>, CancellationToken)` with a native ValueTask
read path. Array-backed and custom/native memory are supported; CRC32, CRC64,
and SHA-256 checks remain enabled. SHA-256 uses a bounded pooled scratch buffer
when the destination memory cannot expose an array. Read through EOF to validate
the complete stream, including its final block check.

```csharp
using var input = File.OpenRead("input.tar.xz");
using var xz = new SharpCompress.Compressors.Xz.XZStream(input);
using var output = File.Create("output.tar");
var buffer = new byte[65536];
int read;
while ((read = await xz.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
{
    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
}
```

Disposing these low-level XZ streams releases their owned filter buffers without
closing the caller-provided input; dispose the input separately. The existing
array-based async signatures are unchanged.

## CRC-Checking Stream Lifetime

`SharpCompressStream` rejects reading and starting recording after disposal. Its pooled ring buffer is released even when disposal of the underlying stream fails.

On .NET 8 and later, `LzmaStream.Read(Span<byte>)` decodes directly into the supplied slice from the output window. It follows the same read-mode restrictions as synchronous array reads.

`LzmaStream` also rejects reads and writes after disposal. Failed initialization releases internal buffers without closing the supplied stream; successful construction retains the specified `leaveOpen` semantics. Disposal releases internal buffers even if finalization or underlying stream disposal throws.

On modern .NET targets, async LZMA2 reads may prefetch the current compressed
chunk (at most 64 KiB) using async I/O before producing output. They never prefetch
the following chunk header. Decoding the buffered payload uses CPU-only batches
of at most 16 KiB of output between cancellation checks. Cancellation or failure
during a partial fill does not permit unsafe decoding of uninitialized bytes;
disposing the stream returns the input lease. Raw LZMA and legacy-target async
decoding retain their existing streaming paths.

`SharpCompress.Compressors.LZMA.Utilities.CrcCheckStream` validates its expected CRC on disposal. A mismatch throws `ArchiveOperationException`, but pooled buffers are still released. Repeated disposal is safe, including after failed CRC validation. Once disposed, `CanWrite` is `false`, and `Write` / `WriteAsync` throw `ObjectDisposedException`.

## Related Documentation

- [USAGE.md](USAGE.md) - Complete code examples
- [FORMATS.md](FORMATS.md) - Supported formats
- [PERFORMANCE.md](PERFORMANCE.md) - API selection guide

## 7z Decoder Lifetime

Both `Dispose()` and `DisposeAsync()` release a 7z archive's cached folder
decoder, including after partially reading an entry. Temporary encoded-header
decoders are released after parsing or validation failure. Decoder cleanup
returns pooled input and dictionary buffers without closing a borrowed archive
source; the archive's `LeaveStreamOpen` setting still controls source ownership.

Opening another entry can invalidate the previous entry stream. Dispose it
before advancing. For any 7z archive, use `ExtractAllEntries()` or
`ExtractAllEntriesAsync()` to open a sequential reader. Keep the archive open
while consuming the reader. Disposing the 7z reader leaves the archive's source open.

## 7z Encrypted Decoding Errors

AES-encrypted 7z codec data errors, encrypted-header CRC failures and entry CRC mismatches throw `SharpCompress.Common.CryptographicException`,
with the original decoder error in `InnerException`. The exception can indicate either an
incorrect password or corrupt encrypted data; 7z AES has no independent password verifier.
`CryptographicException(string message, Exception inner)` preserves an underlying failure.
Unencrypted codec errors retain their existing behavior. This does not guarantee detection
of every incorrect password, particularly for data without compression or integrity checking.

## 7z Encryption Detection

For 7z archives, `IsEncrypted` is true when any entry has an AES-encrypted data stream.
Streamless empty files and directories are not encrypted. Archives without files return false.
