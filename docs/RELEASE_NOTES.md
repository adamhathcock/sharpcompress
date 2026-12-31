# Release compatibility notes

## 0.51

### Highlights

- Read [Microsoft Cabinet files](FORMATS.md#cab-format-notes) with `ReaderFactory`
  or `CabReader`. The forward-only reader extracts stored and MSZIP data.
- Write [password-protected ZIP](API_CHANGES_0.50_TO_0.51.md#zip-encryption)
  and [7z archives](API_CHANGES_0.50_TO_0.51.md#7z-encryption). With 7z you
  can also encrypt file names. ZIP64 writing now supports non-seekable output.
- Use `ArchiveDetector` to identify a format and its supported APIs, or
  `ArchiveInspector` for detailed metadata. These replace
  [`ArchiveFactory.GetArchiveInformation`](API_CHANGES_0.50_TO_0.51.md#archive-detection-and-information).
- Enable [optional parallelism](API_CHANGES_0.50_TO_0.51.md#optional-parallelism)
  for supported 7z LZMA2 reads and streaming WinZip AES key derivation.

### Before upgrading

See the [0.50 to 0.51 migration guide](API_CHANGES_0.50_TO_0.51.md) for API
replacements and examples.

- The package no longer includes a `net6.0` assembly. .NET 6 and 7 projects
  use the `netstandard2.1` assembly.
- Rebuild consumers of [`IEntry.Crc`](API_CHANGES_0.50_TO_0.51.md#nullable-entry-crcs).
  Its type changed from `long` to `uint?`. A missing CRC is `null`; zero is valid.
- Move [`CheckCrc`](API_CHANGES_0.50_TO_0.51.md#entry-checksum-validation) from
  `ExtractionOptions` to `ReaderOptions`. It defaults to `true` and applies to
  direct entry reads as well as extraction, including encrypted RAR 2.9–4.x entries.
- Check the new defaults for [7z metadata](API_CHANGES_0.50_TO_0.51.md#7z-metadata-limits)
  (250,000 entries and 256 MiB of decoded metadata) and
  [full-path extraction](API_CHANGES_0.50_TO_0.51.md#extraction-output-limits)
  (64 directory levels). Output byte limits are opt-in.
- [Entry timestamps](API_CHANGES_0.50_TO_0.51.md#entry-timestamps) now use local
  time. Pass UTC explicitly when writing a known instant.
- [TAR saves](API_CHANGES_0.50_TO_0.51.md#tar-metadata) preserve links. Review
  [source positions and sizes](API_CHANGES_0.50_TO_0.51.md#tar-source-streams)
  and handle [truncation and bad header checksums](API_CHANGES_0.50_TO_0.51.md#truncated-tar-entries-and-reader-failures).

### Reading and writing archives

- The 7z writer now compresses LZMA2 data that it stored before. This affected most
  files that compress to more than 64 KiB. Existing archives are valid.
- ZIP entries with a data descriptor now release their decoder when the entry is
  closed, so PPMd entries can reuse one dictionary.
- [Listing a damaged archive again](API_CHANGES_0.50_TO_0.51.md#listing-a-damaged-archive-again)
  repeats the error instead of returning a partial list.
- [Truncated entries of ZIP, RAR, ARJ, ACE, ARC and GZip files](API_CHANGES_0.50_TO_0.51.md#truncated-entries-of-other-formats)
  now throw `IncompleteArchiveException`, including when the CRC check is off or
  when a reader skips the entry.
- [Concatenated streams](API_CHANGES_0.50_TO_0.51.md#concatenated-streams) can
  produce more output than before. Check standalone GZip provider selection,
  trailer metadata and [fallback entry names](USAGE.md#gzip-entry-names-and-trailers).

LZMA2 now checks the same 64 MiB default against retained decoder history, not
the declared dictionary size. Small 7z and XZ streams can declare a larger
dictionary and still extract. Archives whose history grows past the limit
still need the startup override below.

`AddAllFromDirectory`, `WriteAll` and their async variants now add an entry for
each matching directory that is empty on disk. Output for trees without empty
directories is unchanged. Code that adds those directories by hand after calling
`AddAllFromDirectory` must stop doing so, because the second entry is rejected as
a duplicate. A `fileSearchFunc` passed to `WriteAll` can now receive the path of
an empty directory. See [empty directories](API.md#empty-directories).

## 0.50.9

0.50.9 introduced process-wide [decompression dictionary limits](API.md#decompression-dictionary-limits).
The new 64 MiB LZMA2 limit can make valid 7z and XZ archives that extracted in
0.50.8 throw `InvalidFormatException`. For trusted archives that need a larger
dictionary, configure the limit once at application startup, before opening
archives:

```csharp
SharpCompress.Common.DictionarySizeLimits.Lzma2 = 256L << 20; // 256 MiB
```

This also raises the limit for other LZMA2 streams in the same process. Keep
extraction output and concurrency limits separate.
