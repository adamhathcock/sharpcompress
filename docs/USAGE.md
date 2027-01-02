# SharpCompress Usage

## Async/Await Support

SharpCompress now provides full async/await support for all I/O operations. All `Read`, `Write`, and extraction operations have async equivalents ending in `Async` that accept an optional `CancellationToken`. This enables better performance and scalability for I/O-bound operations.

**Key Async Methods:**
- `reader.WriteEntryToAsync(stream, cancellationToken)` - Extract entry asynchronously  
- `reader.WriteAllToDirectoryAsync(path, cancellationToken: cancellationToken)` - Extract all asynchronously
- `writer.WriteAsync(filename, stream, modTime, cancellationToken)` - Write entry asynchronously
- `writer.WriteAllAsync(directory, pattern, searchOption, cancellationToken)` - Write directory asynchronously
- `entry.OpenEntryStreamAsync(cancellationToken)` - Open entry stream asynchronously

See [Async Examples](#async-examples) section below for usage patterns.

## Stream Rules

Dispose archives, readers, writers and entry streams with `using` or `await using`.
When you pass a file path to `ReaderFactory` or `ArchiveFactory`, the library
opens and closes the file by default. For an existing stream, pass
`ReaderOptions.ForExternalStream` to retain ownership. A fresh `new ReaderOptions()`
defaults to `LeaveStreamOpen = false`. For writers, set `LeaveStreamOpen` on
the writer options. Leaving a stream open does not restore its position.

```C#
using var input = File.OpenRead("archive.zip");
using (var reader = ReaderFactory.OpenReader(input, ReaderOptions.ForExternalStream))
{
    reader.WriteAllToDirectory(@"D:\output");
}
input.Position = 0; // The caller can reuse this seekable stream.
```

When a low-level codec would close your stream, pass
[`SharpCompressStream.CreateNonDisposing(stream)`](API.md#non-disposing-streams)
and dispose the wrapper and codec normally.

## Opening files

Use [file open options](API.md#file-open-options) to change sharing or protect
an existing output file. Start with the preset for the operation:

```csharp
using var archive = ArchiveFactory.OpenArchive("input.zip", new ReaderOptions
{
    FileOpenOptions = FileOpenOptions.ForReading with
    {
        Share = FileShare.Read | FileShare.Delete,
        Options = FileOptions.RandomAccess,
    },
});

// Fail if output.zip already exists. The default would replace its contents.
using var writer = WriterFactory.OpenWriter("output.zip", ArchiveType.Zip,
    new WriterOptions(CompressionType.Deflate)
    {
        FileOpenOptions = FileOpenOptions.ForWriting with { Mode = FileMode.CreateNew },
    });
```

For extraction, use `new ExtractionOptions { Overwrite = false }` to protect
existing files regardless of the file mode in `FileOpenOptions`.

## GZip entry names and trailers

For a standalone GZip entry with a missing or empty header filename, the Archive and Reader APIs derive `Entry.Key` from the source filename. `sample.txt.gz` becomes `sample.txt`, `sample.tgz` becomes `sample.tar`, and other filenames get an `.out` suffix so you can extract beside the source. If the stream has no filename or stripping `.gz` leaves no usable name, the key is `data`.

Standalone GZip files expose one entry containing all members. On seekable streams, `Entry.Size` and `Entry.Crc` come from the last eight bytes of the file. On forward-only streams, `Entry.Size` returns zero and `Entry.Crc` returns `null`. Reading to the end checks for another GZip member, which can require waiting for end of input.

With `ReaderOptions.CheckCrc` enabled (the default), full reads and extraction validate each member's CRC and size. See [GZip Members](FORMATS.md#gzip-members) for custom DEFLATE provider limitations.

When extracting several unnamed streams into one directory, set `ExtractionOptions.Overwrite = false` to avoid replacing an existing `data` file.

## Entry timestamps

Read entry times as nullable local `DateTime` values. When writing a known
instant, pass a UTC `DateTime` such as `fileInfo.LastWriteTimeUtc`. Writers
interpret `DateTimeKind.Unspecified` as local wall time. See the
[timestamp grid](TIMESTAMPS.md) for format limits and defaults.

## Samples

Also, look over the tests for more thorough [examples](https://github.com/adamhathcock/sharpcompress/tree/master/tests/SharpCompress.Test)

### Create Zip Archive from multiple files
```C#
using(var archive = ZipArchive.CreateArchive())
{
    archive.AddEntry("file01.txt", "C:\\file01.txt");
    archive.AddEntry("file02.txt", "C:\\file02.txt");
    archive.SaveTo("C:\\temp.zip", new ZipWriterOptions(CompressionType.Deflate));
}
```

### Create Zip Archive from all files in a directory to a file

```C#
using (var archive = ZipArchive.CreateArchive())
{
    archive.AddAllFromDirectory("D:\\temp");
    archive.SaveTo("C:\\temp.zip", new ZipWriterOptions(CompressionType.Deflate));
}
```

### Create Zip Archive from all files in a directory and save in memory

```C#
using var memoryStream = new MemoryStream();
using (var archive = ZipArchive.CreateArchive())
{
    archive.AddAllFromDirectory("D:\\temp");
    archive.SaveTo(memoryStream, new ZipWriterOptions(CompressionType.Deflate)
                                {
                                    LeaveStreamOpen = true
                                });
}
//reset memoryStream to be usable now
memoryStream.Position = 0;
```

### Extract all files from a rar file to a directory using RarArchive

Note: Extracting a solid rar or 7z file needs to be done in sequential order to get acceptable decompression speed.
`ExtractAllEntries` opens a sequential reader for solid archives and any 7z
archive. For a RAR file that may be non-solid, use `archive.WriteToDirectory()`
to select the appropriate extraction path automatically.

```C#
// Use ReaderOptions for open-time behavior and ExtractionOptions for extract-time behavior
using (var archive = RarArchive.OpenArchive("Test.rar", ReaderOptions.ForFilePath))
{
    // Simple extraction with RarArchive; this WriteToDirectory pattern works for all archive types
    archive.WriteToDirectory(
        @"D:\temp",
        new ExtractionOptions
        {
            ExtractFullPath = true,
            Overwrite = true,
            BufferSize = 131072,
        }
    );
}
```

On Windows, SharpCompress replaces invalid characters such as `?` in file and directory names with `_`.
For example, `what?/a.txt` and `what_/a.txt` both extract to `what_\a.txt`.
By default, the later file replaces the earlier one. Set `ExtractionOptions.Overwrite = false`
to keep the first file and stop extraction with an `IOException` if the target already exists.

### Limit output when extracting untrusted archives

Full-path extraction limits directory depth to 64 levels by default. You can lower that limit and set optional byte limits based on how much output your application can accept. The total byte budget resets for each extraction call.

```csharp
using var archive = ArchiveFactory.OpenArchive("upload.zip");
archive.WriteToDirectory(
    outputDirectory,
    new ExtractionOptions
    {
        MaxDirectoryDepth = 16,
        MaxEntryBytes = 100L * 1024 * 1024,
        MaxTotalBytes = 500L * 1024 * 1024,
    }
);
```

Extract into a dedicated directory so you can discard it if `ExtractionException` is thrown. For a hard disk usage limit, apply quotas to both the destination and the system temporary directory.

Leave `ReaderOptions.EnableParallelism` disabled for untrusted 7z archives to avoid buffering entire decoded folders on disk. If you enable parallelism, set `ReaderOptions.MaxSevenZipParallelFolderBytes` when opening the archive to control temporary storage per folder (default 256 MiB). Larger folders decode sequentially. Concurrent decodes can each use up to this amount, even with a smaller extraction output limit.

### Iterate over all files from a Rar file using RarArchive

```C#
using (var archive = RarArchive.OpenArchive("Test.rar"))
{
    foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
    {
        Console.WriteLine($"{entry.Key}: {entry.Size} bytes");
    }
}
```

### Limit 7z entries

By default, reading 7z metadata throws `InvalidFormatException` if the archive declares more than 250,000 entries, including directories and empty files. This can happen when you first enumerate entries. Set `ReaderOptions.MaxSevenZipEntries` to a lower value for smaller workloads, or raise it for trusted archives if memory permits. This limits the entry count, not total memory or extracted bytes.

```csharp
using var archive = ArchiveFactory.OpenArchive("example.7z", new ReaderOptions
{
    MaxSevenZipEntries = 10_000,
    MaxSevenZipDecodedMetadataBytes = 32L << 20 // 32 MiB
});
```

`MaxSevenZipDecodedMetadataBytes` defaults to 256 MiB per archive. The encoded header and additional metadata streams share this limit. Exceeding it throws `InvalidFormatException`. Zero allows no decoded metadata bytes. Plain header bytes, decoder buffers and extracted file contents are outside this limit, so process memory can exceed it.

### Check 7z entry CRCs

7z entry streams check each entry's stored CRC when the entry is read to its end. A mismatch throws `InvalidFormatException`, or `CryptographicException` for AES-encrypted entries. Entries that are only partly read or skipped are not checked. To read damaged entries without the check, turn it off when opening the archive:

```csharp
using var archive = ArchiveFactory.OpenArchive("example.7z", new ReaderOptions
{
    CheckCrc = false
});
```

This setting applies to direct reads and extraction for the lifetime of the archive.
See [entry checksums](API.md#entry-checksums) for other formats.

### Extract solid Rar or 7Zip archives with progress reporting

For optimal performance with solid Rar and 7Zip archives, extract entries sequentially. `WriteToDirectory` handles that internally for simple extraction. Use `ExtractAllEntries` when you need to manually iterate in sequential order.

```C#
using SharpCompress.Common;
using SharpCompress.Readers;

var progress = new Progress<ProgressReport>(report =>
{
    Console.WriteLine($"Extracting {report.EntryPath}: {report.PercentComplete}%");
});

using (var archive = RarArchive.OpenArchive("archive.rar",
    ReaderOptions.ForFilePath
        .WithProgress(progress)))
{
    archive.WriteToDirectory(
        @"D:\output",
        new ExtractionOptions { ExtractFullPath = true, Overwrite = true }
    );
}
```

Manual sequential extraction for a known solid RAR:

```C#
using (var archive = RarArchive.OpenArchive("solid.rar",
    ReaderOptions.ForFilePath.WithProgress(progress)))
using (var reader = archive.ExtractAllEntries())
{
    while (reader.MoveToNextEntry())
    {
        if (!reader.Entry.IsDirectory)
        {
            reader.WriteEntryToDirectory(@"D:\output");
        }
    }
}
```

### Extract a compressed TAR archive

```C#
using (Stream stream = File.OpenRead("Tar.tar.bz2"))
using (var reader = ReaderFactory.OpenReader(stream))
{
    while (reader.MoveToNextEntry())
    {
        if (!reader.Entry.IsDirectory)
        {
            Console.WriteLine(reader.Entry.Key);
            reader.WriteEntryToDirectory(@"C:\temp");
        }
    }
}
```

For `.tar.gz`, `.tar.bz2`, `.tar.xz`, and `.tar.zst`, advance the reader until
`MoveToNextEntry()` or `MoveToNextEntryAsync()` returns `false`. The final
call can report a checksum or size error after the last file has been written.
Stopping early releases the decoder without reading ahead to verify the trailer.

The reader checks for the end of the compressed stream through up to 1 MiB of
decompressed padding after the TAR end marker. It reads at most one more byte
to distinguish a longer tail from EOF. With a longer tail, enumeration can
finish successfully without verifying the trailer. Plain TAR, `.tar.Z`, and
`.tar.lz` do not perform this extra read.

### Read a single entry as a stream

```C#
using (Stream stream = File.OpenRead("Tar.tar.bz2"))
using (var reader = ReaderFactory.OpenReader(stream))
{
    while (reader.MoveToNextEntry())
    {
        if (!reader.Entry.IsDirectory && reader.Entry.Key == "report.csv")
        {
            using var entryStream = reader.OpenEntryStream();
            using var destination = File.Create("report.csv");
            entryStream.CopyTo(destination);
            break;
        }
    }
}
```

An entry may fail after some bytes have already been copied. Discard partial
output and dispose the entry stream before deciding whether to continue. If
`reader.Cancelled` is true, stop reading the archive. See
[forward-only reading](API.md#forward-only-reading) for details.

### Use WriterFactory to write all files from a directory in a streaming manner.

```C#
using (Stream stream = File.Create("C:\\temp.tgz"))
using (var writer = WriterFactory.OpenWriter(
    stream,
    ArchiveType.Tar,
    WriterOptions.ForTar(CompressionType.GZip).WithLeaveStreamOpen(true)))
{
    writer.WriteAll("D:\\temp", "*", SearchOption.AllDirectories);
}
```

`WriteAll` and `AddAllFromDirectory` also include [matching empty directories](API.md#empty-directories).

### Write a TAR entry from the current position

To omit a 16-byte prefix, position the source and pass the remaining length
to `TarWriter`. The same rule applies to `WriteAsync`. For a pipe, supply the
known byte count before starting the entry.

```C#
using var source = File.OpenRead("prefixed.bin");
if (source.Length < 16)
    throw new InvalidDataException("Missing prefix.");
source.Position = 16;
using var output = File.Create("payload.tar");
using var writer = new TarWriter(output,
    new TarWriterOptions(CompressionType.None, finalizeArchiveOnClose: true));
writer.Write("payload.bin", source, modificationTime: null, size: source.Length - source.Position);
```

If you omit `size`, `TarWriter` uses the entire length even after a seek.
A short seekable source is rejected before anything is written. Any other short
source leaves an incomplete archive, so discard the output.
For `TarArchive.AddEntry`, saving rewinds the source; see [TAR file writing](TAR_SPEC.md#file-writing)
and [preserving existing links](TAR_SPEC.md#metadata-surface).

### Use ArchiveFactory to autodetect and open archives

```C#
using (var archive = ArchiveFactory.OpenArchive("archive.zip"))
{
    Console.WriteLine($"Detected {archive.Type}");
    archive.WriteToDirectory(@"D:\output");
}
```

### Detect the format and choose the right API

```C#
using SharpCompress.Detection;

var archivePath = "archive.arc";
var detection = ArchiveDetector.DetectArchive(archivePath);
if (detection is null)
{
    Console.WriteLine("Not a supported archive");
}
else if (detection.SupportedApis.HasFlag(ArchiveAccessMode.Archive))
{
    using var archive = ArchiveFactory.OpenArchive(archivePath);
    archive.WriteToDirectory(@"D:\output");
}
else
{
    using var reader = ReaderFactory.OpenReader(archivePath);
    reader.WriteAllToDirectory(@"D:\output");
}
```

`DetectArchive` does not enumerate entries. It reports both Archive and Reader API availability; reader-only formats include Ace, Arc, Arj, Cab, standalone LZW, and compressed TAR wrappers.

### Inspect archive metadata

```C#
using SharpCompress.Detection;

var information = ArchiveInspector.InspectArchive(archivePath);
if (information is not null)
{
    Console.WriteLine($"Entries: {information.EntryCount}");
    Console.WriteLine($"Compressed bytes: {information.CompressedPayloadSize}");
    Console.WriteLine($"Solid streams: {information.SolidStreamCount}");
}
```

`InspectArchive` parses archive metadata, which can require a complete sequential scan for TAR and compressed TAR files. It returns partial information for encrypted headers without a password or missing archive parts; inspect `Status` and `Limitations` before using nullable metadata values.

Detection and inspection entry points and result types are in the `SharpCompress.Detection` namespace.

The stream overload preserves the caller's current position and leaves the supplied stream open.

For TAR entry metadata, `TarEntry.Mode`, `UserId`, and `GroupId` are nullable:
`null` means unspecified, not zero. Use `entry.UserId is long userId` to handle a
known ID, or `entry.UserId ?? 0` if the application deliberately wants a fallback.
The former `UserID` property is now named `UserId`. Newly added entries keep null
metadata in memory; saving supplies mode `0777` and owner/group `0/0` only in the
output headers.

### Open multi-volume archives

```C#
var parts = ArchiveFactory.GetFileParts("archive.part1.rar")
    .Select(path => new FileInfo(path))
    .ToArray();

using (var archive = ArchiveFactory.OpenArchive(parts))
{
    archive.WriteToDirectory(@"D:\output");
}
```

### Use ReaderOptions for self-extracting archives and detection hints

For [ZIP files with a prefix](FORMATS.md#zip-format-notes), use the seekable
Archive API without special options. `LookForHeader` controls the RAR and 7z
signature searches.

```C#
var sfxOptions = ReaderOptions.ForSelfExtractingArchive("password");
using (var archive = RarArchive.OpenArchive("setup.exe", sfxOptions))
{
    archive.WriteToDirectory(@"D:\output");
}

using (Stream stream = File.OpenRead("backup"))
using (var reader = ReaderFactory.OpenReader(
    stream,
    ReaderOptions.ForExternalStream.WithExtensionHint("tar.gz")))
{
    while (reader.MoveToNextEntry())
    {
        if (!reader.Entry.IsDirectory)
        {
            reader.WriteEntryToDirectory(@"D:\output");
        }
    }
}
```

### Write ZIP entries with per-entry options

```C#
using Stream archiveStream = File.Create("output.zip");
using var writer = new ZipWriter(
    archiveStream,
    new ZipWriterOptions(CompressionType.Deflate)
    {
        ArchiveComment = "Archive comment",
        UseZip64 = true,
    });

using Stream source = File.OpenRead("input.txt");
writer.Write("entry.txt", source, new ZipWriterEntryOptions
{
    CompressionType = CompressionType.ZStandard,
    CompressionLevel = 3,
    EntryComment = "Entry comment",
    ModificationDateTime = DateTime.UtcNow,
    EnableZip64 = true,
});
```

### Write a password-protected ZIP

Set `Password` to encrypt each file with WinZip AES-256. File names, directory
entries and comments remain visible. Use the same password in `ReaderOptions`
when extracting.

```C#
using Stream output = File.Create("protected.zip");
using var writer = WriterFactory.OpenWriter(
    output,
    ArchiveType.Zip,
    new ZipWriterOptions(CompressionType.Deflate) { Password = password });

using Stream source = File.OpenRead("report.csv");
writer.Write("report.csv", source, DateTime.Now);
```

The same options work with `OpenAsyncWriter` and `ZipArchive.SaveTo`. To select
AES-128, set `EncryptionType = ZipEncryptionType.Aes128` from `SharpCompress.Common.Zip`.
Use `ZipEncryptionType.PkwareTraditional` only for compatibility with tools that
cannot read AES; it offers weak protection.

### Write ZIP64 to a non-seekable stream

Pass `ZipWriterOptions` directly to the general writer factory. Enable ZIP64 before
writing entries whose compressed or uncompressed sizes may reach 4 GiB; it cannot
be enabled retroactively after a non-seekable entry's header has been written.
The same options work with seekable output and synchronous `OpenWriter`.

```C#
// outputStream can be a caller-owned network stream or pipe.
await using var writer = await WriterFactory.OpenAsyncWriter(
    outputStream,
    ArchiveType.Zip,
    new ZipWriterOptions(CompressionType.Deflate)
    {
        UseZip64 = true,
        LeaveStreamOpen = true,
    },
    cancellationToken);

using Stream source = File.OpenRead("large-file.bin");
await writer.WriteAsync("large-file.bin", source, DateTime.UtcNow, cancellationToken);
```

### Write a 7z archive

```C#
using Stream stream = File.Create("output.7z");
using var writer = WriterFactory.OpenWriter(
    stream,
    ArchiveType.SevenZip,
    new SevenZipWriterOptions(CompressionType.LZMA2)
    {
        CompressHeader = true,
    });

using Stream source = File.OpenRead("input.txt");
writer.Write("input.txt", source, DateTime.UtcNow);
```

### Extract zip which has non-utf8 encoded filename(cp932)

```C#
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var encoding = Encoding.GetEncoding(932);
var opts = new ReaderOptions()
    .WithArchiveEncoding(new ArchiveEncoding
    {
        Default = encoding
    });

using var archive = ZipArchive.OpenArchive("test.zip", opts);
foreach(var entry in archive.Entries)
{
    Console.WriteLine($"{entry.Key}");
}
```

## Custom Compression Providers

Start with `CompressionProviderRegistry.Default` and replace the codec you
want to change. This example uses the system DEFLATE decoder for a ZIP file.

```C#
using SharpCompress.Providers;
using SharpCompress.Providers.System;

var customRegistry = CompressionProviderRegistry.Default
    .With(new SystemDeflateCompressionProvider());

var readerOptions = ReaderOptions.ForFilePath.WithProviders(customRegistry);
using var reader = ReaderFactory.OpenReader("archive.zip", readerOptions);
reader.WriteAllToDirectory(@"D:\output");
```

For standalone `.gz` reads, the Archive and Reader APIs handle the GZip
header and request a DEFLATE decoder. They substitute the built-in decoder
for `SystemDeflateCompressionProvider` so they can locate each trailer.
Other custom DEFLATE providers may return only the first member. Keep the
default for [concatenated GZip](FORMATS.md#gzip-members). A GZip wrapper
around TAR uses the GZip provider.

The registry is immutable. `With(provider)` returns a new registry and replaces any existing provider for that provider's `CompressionType`. You can inspect or use providers directly with `GetProvider`, `CreateCompressStream`, `CreateDecompressStream`, and their async/context overloads, but most application code should flow the registry through `ReaderOptions` or `WriterOptions` so archive readers and writers can supply the right `CompressionContext`.

To implement a custom provider, implement `ICompressionProvider` directly or derive from `CompressionProviderBase` for default async methods. Derive from `DecompressionOnlyProviderBase` for read-only codecs. Providers can use `CompressionContext` for stream size, seekability, reader options, compression properties, and format-specific metadata.

The registry also exposes `GetCompressingProvider` (now returning `ICompressionProviderHooks`) when a compression format needs pre- or post-stream data (e.g., LZMA/PPMd). Implementations that need extra headers can supply those bytes through the `ICompressionProviderHooks` members while the rest of the API still works through the `Providers` property.

## Async Examples

### Async Reader Examples

**Extract single entry asynchronously:**
```C#
using Stream stream = File.OpenRead("archive.zip");
await using var reader = await ReaderFactory.OpenAsyncReader(stream, cancellationToken: cancellationToken);
while (await reader.MoveToNextEntryAsync(cancellationToken))
{
    if (!reader.Entry.IsDirectory)
    {
        using var outputStream = File.Create("output.bin");
        await reader.WriteEntryToAsync(outputStream, cancellationToken);
        break;
    }
}
```

**Extract all entries asynchronously:**
```C#
using Stream stream = File.OpenRead("archive.tar.gz");
await using var reader = await ReaderFactory.OpenAsyncReader(stream, cancellationToken: cancellationToken);
await reader.WriteAllToDirectoryAsync(
    @"D:\temp",
    cancellationToken: cancellationToken
);
```

**Open and process entry stream asynchronously:**
```C#
await using var archive = await ZipArchive.OpenAsyncArchive("archive.zip", cancellationToken: cancellationToken);
await foreach (var entry in archive.EntriesAsync)
{
    if (!entry.IsDirectory)
    {
        using var entryStream = await entry.OpenEntryStreamAsync(cancellationToken);
        // Process the decompressed stream asynchronously
        await ProcessStreamAsync(entryStream, cancellationToken);
    }
}
```

### Async Writer Examples

**Write single file asynchronously:**
```C#
using Stream archiveStream = File.Create("output.zip");
await using var writer = await WriterFactory.OpenAsyncWriter(archiveStream, ArchiveType.Zip, new WriterOptions(CompressionType.Deflate), cancellationToken);
using Stream fileStream = File.OpenRead("input.txt");
await writer.WriteAsync("entry.txt", fileStream, DateTime.Now, cancellationToken);
```

**Write entire directory asynchronously:**
```C#
using Stream stream = File.Create("backup.tar.gz");
await using var writer = await WriterFactory.OpenAsyncWriter(stream, ArchiveType.Tar, new WriterOptions(CompressionType.GZip), cancellationToken);
await writer.WriteAllAsync(
    @"D:\files",
    "*",
    SearchOption.AllDirectories,
    cancellationToken
);
```

**Write with progress tracking and cancellation:**
```C#
using var cts = new CancellationTokenSource();

// Set timeout or cancel from UI
cts.CancelAfter(TimeSpan.FromMinutes(5));

using Stream stream = File.Create("archive.zip");
var options = WriterOptions.ForZip().WithProgress(
    new Progress<ProgressReport>(report => Console.WriteLine(report.EntryPath)));
try
{
    await using var writer = await WriterFactory.OpenAsyncWriter(stream, ArchiveType.Zip, options, cts.Token);
    await writer.WriteAllAsync(@"D:\data", "*", SearchOption.AllDirectories, cts.Token);
}
catch (OperationCanceledException)
{
    Console.WriteLine("Writing cancelled; discard the incomplete archive.");
    throw;
}
```

### Archive Async Examples

**Extract from archive asynchronously:**
```C#
await using var archive = await ZipArchive.OpenAsyncArchive("archive.zip", cancellationToken: cancellationToken);
// Simple async extraction - works for all archive types
await archive.WriteToDirectoryAsync(
    @"C:\output",
    cancellationToken: cancellationToken
);
```

See the [performance guide](PERFORMANCE.md#streaming-large-files) for async
I/O, cancellation and output limits.

## Malformed input and memory use

ZIP64 end-record extensible data is skipped with bounded buffering. Invalid record sizes and truncated extensible data are rejected rather than driving allocations from the declared size.

ARC LZW compressed data is buffered incrementally from the bytes actually present. A truncated entry is rejected without preallocating its declared compressed size.

ZIP Shrink output buffering grows with decoded output rather than the declared uncompressed size. Invalid codes and output-size mismatches are rejected.

7z header counts and coder property lengths are validated against their backing metadata before allocation. File counts are checked against parsed substreams and empty-stream bitmaps, including external metadata. Encoded headers and additional metadata are buffered incrementally as the decoder produces bytes, rather than preallocating the declared unpacked size.

LZMA/LZMA2 dictionary storage starts small and grows with decoded history, up to the supported dictionary size. These safeguards avoid allocations based solely on forged sizes; they do not impose an overall decompressed-output or process-memory limit.

Shared codecs also check `SharpCompress.Common.DictionarySizeLimits` before
allocating dictionaries/windows or PPMd models. Defaults are 4 MiB for RAR4,
64 MiB for RAR5, LZMA (including LZip), LZMA2 (including XZ), and PPMd, and
128 MiB for Zstandard streaming windows. A tiny RAR5 entry therefore cannot rent
a 256 MiB or 1 GiB window under the default settings.

RAR 7 entries use the same `DictionarySizeLimits.Rar5` setting for version 0
and both version 1 modes. For a trusted archive requiring a 128 MiB
dictionary, set `DictionarySizeLimits.Rar5 = 128L << 20;` at startup if
your memory budget allows it. The decoder checks the declared size against
the limit before extraction, with a minimum allocation of 256 KiB. It adds
segments of up to 1 MiB as history grows, wrapping at the exact declared
size, including fractional sizes. A long solid stream can fill the entire
dictionary. Budget for each concurrent extraction and use a 64-bit process
for dictionaries above 2 GiB. Listing an entry does not allocate its window.

LZMA2 accepts dictionary declarations up to 4 GiB minus one byte if the
history needed for decoding fits within the configured limit and the decoder's
1.5 GiB window. Raising `DictionarySizeLimits.Lzma2` above 1.5 GiB cannot
enable matches that reach farther back.
This is not a cap on total decoded bytes: a dictionary reset starts new history,
and a dictionary that fits can be reused as decoding continues.

These settings are **process-wide**, not per-reader options. Configure them once
at startup if trusted input requires larger dictionaries, for example
`DictionarySizeLimits.Lzma2 = 256L << 20;` for a trusted 7z or XZ archive that
exceeds the LZMA2 limit. A limit error does not imply archive corruption. See the
[0.50.9 compatibility note](RELEASE_NOTES.md#0509) for the change from older
releases. Do not temporarily raise limits around untrusted requests. Bound
extraction output and concurrency separately; dictionary limits are not a
total-memory budget. See the [API reference](API.md#decompression-dictionary-limits).
