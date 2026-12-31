# SharpCompress Performance Guide

## API selection guide

Choose by access pattern and [format support](FORMATS.md#supported-format-table).
Compressed file size alone tells you little about the number of entries,
decoder memory or the work needed to reach a particular file.

| Workload | Start with | Cost to watch |
| --- | --- | --- |
| Select or revisit entries on seekable input | `ArchiveFactory.OpenArchive` | The archive can cache metadata for each entry. A name search with `FirstOrDefault` scans until it finds a match. |
| Read in order from a file, pipe or download | `ReaderFactory.OpenReader` | A reader can process entries without retaining a complete entry list. Skipping an entry can still involve decoding. |
| Extract a solid RAR or 7z | `archive.WriteToDirectory` or `archive.ExtractAllEntries()` | Reopening individual entries can replay earlier data in the same solid block. |
| Write many files once | `WriterFactory.OpenWriter` | A writer can consume and release each input in turn. ZIP still needs directory metadata and 7z writing requires seekable output. |

### Select a single file

Enumerating `archive.Entries` can materialize entry objects. The payloads
remain in the source until read. Avoid `ToList()` for a single lookup.

```csharp
using var archive = ArchiveFactory.OpenArchive("archive.zip");
var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && e.Key == "report.csv");
entry?.WriteToFile("report.csv");
```

### Solid archive optimization

Solid entries share decoder history. Reading a later file can require decoding
the preceding files in its block. For a full extraction, `WriteToDirectory`
selects sequential extraction for solid archives and 7z, unless you enable
[parallel extraction](#extract-zip-entries-and-7z-folders-in-parallel-after-051) for 7z. To process individual
files in order, consume the reader returned by `ExtractAllEntries()`:

```csharp
using var archive = ArchiveFactory.OpenArchive("solid.7z");
using var reader = archive.ExtractAllEntries();
while (reader.MoveToNextEntry())
{
    if (!reader.Entry.IsDirectory && reader.Entry.Key?.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) == true)
        reader.WriteEntryToDirectory("reports");
}
```

The archive must remain open while its reader is in use. Avoid overlapping
entry streams on the same archive. Opening a new 7z entry can invalidate
[the previous decoder](API.md#7z-decoder-lifetime).

### Extract ZIP entries and 7z folders in parallel (after 0.51)

Set `EnableParallelism` to let `WriteToDirectory` and `WriteToDirectoryAsync`
extract ZIP entries, or the folders of a 7z archive, on up to 32 threads. This needs a release after 0.51, .NET 8 or later and an
archive that is one file, opened by path or from a `FileStream`:

```csharp
var options = ReaderOptions.ForFilePath with { EnableParallelism = true };
using var archive = ArchiveFactory.OpenArchive("archive.zip", options);
archive.WriteToDirectory("output");
```

In [our measurements](../tests/SharpCompress.Performance/parallel-zip-results.md)
it is 2 to 8 times faster and uses up to twice the processor time. Each thread has
its own decoder, so memory use grows with the thread count and dictionary size.
For 7z archives with many folders it is 4 to 6 times faster. The LZMA windows of open folders
are limited to 512 MiB in total.
See [parallel extraction](API.md#parallel-extraction-after-051) for the differences from
sequential extraction.

## Streaming large files

Use async I/O when input or output can stall. A memory stream often completes
reads synchronously. CPU work such as decoding still runs during the operation.
Pass cancellation through opening and extraction. For example, given a
caller-owned `Stream input`, a fresh `string outputDirectory` and a
`CancellationToken cancellationToken`:

```csharp
await using var reader = await ReaderFactory.OpenAsyncReader(
    input, ReaderOptions.ForExternalStream, cancellationToken);
var options = new ExtractionOptions
{
    Overwrite = false,
    MaxEntryBytes = 100L * 1024 * 1024,
    MaxTotalBytes = 500L * 1024 * 1024,
};
await reader.WriteAllToDirectoryAsync(outputDirectory, options, cancellationToken);
```

Choose [output limits](API.md#extraction-behavior) for the workload. The total
applies to one extraction call. A loop of separate calls starts a fresh budget
each time. Discard partial output on cancellation or failure. When opening entry
streams manually, include disposal in error handling: closing a partially read
entry may drain it and discover a decoding error. Check
[reader recovery rules](API.md#forward-only-reading) before continuing.

If the format needs seeking, as 7z does, spool the download to a file first.
For compressed TAR, use a reader and account for
[detection across member boundaries](FORMATS.md#compressed-tar-streams).

## Buffer sizing

| Setting | Controls |
| --- | --- |
| `ExtractionOptions.BufferSize` | Copy buffers for extraction methods accepting these options. |
| `WriterOptions.BufferSize` | Writer stream copies. Both copy settings default to `Constants.BufferSize`, initially 81,920 bytes. |
| `ReaderOptions.RewindableBufferSize` | Replay capacity during forward-only detection. Leave unset unless the probe needs more space. |
| `Stream.CopyTo` / `CopyToAsync` buffer argument | A copy you perform yourself. Direct stream copies bypass extraction budgets. |

Try a larger copy buffer only if small reads or writes dominate the workload.
Measure at the expected concurrency: every active stream can hold its own
decoder, buffers and dictionary. [Dictionary limits](API.md#decompression-dictionary-limits)
apply to specific codecs. Pooled arrays may exceed their requested length,
and the pool can retain memory after disposal. An open ZIP reader or archive
can also retain one cleared PPMd I1 dictionary up to 16 MiB plus metadata.
Dispose it promptly even when keeping its source stream open.

## Compression level trade-offs

Measure time and output size using representative inputs. For ZIP DEFLATE,
compare levels 1, 6 and 9 on the same files. Already compressed input such as
JPEG may benefit from storing it with `CompressionType.None`.

```csharp
using var output = File.Create("fast.zip");
using var writer = WriterFactory.OpenWriter(
    output, ArchiveType.Zip, WriterOptions.ForZip().WithCompressionLevel(1));
writer.WriteAll("source", "*", SearchOption.AllDirectories);
```

Compression levels are codec-specific. For TAR, choose an available
[output wrapper](TAR_SPEC.md#supported-output-compression) such as GZip,
BZip2 or LZip. TAR.XZ is read-only. For LZMA and LZMA2, include dictionary
memory and the reader's limits when choosing writer settings.

## Measuring a change

1. Compare the same fixtures, API and destination. Verify order, names, sizes
   and output hashes outside the timed run. Measure a prefix and a full read
   separately; include disposal when measuring total work.
2. Separate cold and warm runs, inline async completion and actual suspension,
   and memory-backed and file-backed I/O. Count underlying reads and bytes to
   explain unexpected differences.
3. Record throughput, allocated bytes, peak memory and memory retained after
   disposal. A managed heap snapshot cannot measure all four. Repeat with
   concurrent streams if pooling or caching changed.

See the [benchmark commands and reports](../tests/SharpCompress.Performance/README.md),
[decision rules](../.agents/skills/sharpcompress-performance/SKILL.md#decision-rules)
and [open experiments](roadmap.md#conditional-performance-experiments).
