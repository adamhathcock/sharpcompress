# Release compatibility notes

## Unreleased

See the [0.50 to 0.51 migration guide](API_CHANGES_0.50_TO_0.51.md) for API
replacements and target framework changes. Check these behaviors before upgrading:

- [Entry timestamps](API_CHANGES_0.50_TO_0.51.md#entry-timestamps) now use local
  time. Pass UTC explicitly when writing a known instant.
- [TAR saves](API_CHANGES_0.50_TO_0.51.md#tar-metadata) preserve links. Review
  [source positions and sizes](API_CHANGES_0.50_TO_0.51.md#tar-source-streams)
  and handle [truncation during reads or disposal](API_CHANGES_0.50_TO_0.51.md#truncated-tar-entries-and-reader-failures).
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
