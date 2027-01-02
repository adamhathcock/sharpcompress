# Formats

## Accessing Archives

* Archive classes allow random access to a seekable stream.
* Reader classes allow forward-only reading on a stream.
* Writer classes allow forward-only Writing on a stream.
* [Archive timestamps](TIMESTAMPS.md) compares time zones, precision, missing values and writer defaults by format.

## Supported Format Table

| Archive Format     | Compression Format(s)                                               | Compress/Decompress | Archive API     | Reader API | Writer API      |
| ------------------ | ------------------------------------------------------------------- | ------------------- | --------------- | ---------- | --------------- |
| Ace                | None                                                                | Decompress          | N/A             | AceReader  | N/A             |
| Arc                | None, Packed, Squeezed, Crunched                                    | Decompress          | N/A             | ArcReader  | N/A             |
| Arj                | None, ARJ methods 1–4                                                | Decompress          | N/A             | ArjReader  | N/A             |
| Cab (5)            | None, MSZIP                                                         | Decompress          | N/A             | CabReader  | N/A             |
| LZW (.Z)           | LZW                                                                 | Decompress          | N/A             | LzwReader  | N/A             |
| Rar (1)            | Rar                                                                 | Decompress          | RarArchive      | RarReader  | N/A             |
| Zip (2)            | None, Shrink, Reduce, Implode, DEFLATE, Deflate64, BZip2, LZMA, PPMd, ZStandard, XZ | Both                | ZipArchive      | ZipReader  | ZipWriter       |
| Tar                | None                                                                | Both                | TarArchive      | TarReader  | TarWriter (3)   |
| Tar.GZip           | DEFLATE                                                             | Both                | N/A             | TarReader  | TarWriter (3)   |
| Tar.BZip2          | BZip2                                                               | Both                | N/A             | TarReader  | TarWriter (3)   |
| Tar.Zstandard      | ZStandard                                                           | Decompress          | N/A             | TarReader  | N/A             |
| Tar.LZip           | LZMA                                                                | Both                | N/A             | TarReader  | TarWriter (3)   |
| Tar.XZ             | LZMA2                                                               | Decompress          | N/A             | TarReader  | N/A             |
| Tar.LZW            | LZW                                                                 | Decompress          | N/A             | TarReader  | N/A             |
| GZip (single file) | DEFLATE                                                             | Both                | GZipArchive     | GZipReader | GZipWriter      |
| BZip2 (.bz2)       | BZip2                                                               | Decompress          | N/A             | (6)        | N/A             |
| LZip (.lz)         | LZMA                                                                | Decompress          | N/A             | (6)        | N/A             |
| XZ (.xz)           | LZMA2                                                               | Decompress          | N/A             | (6)        | N/A             |
| Zstandard (.zst)   | ZStandard                                                           | Decompress          | N/A             | (6)        | N/A             |
| 7Zip (4)           | LZMA, LZMA2, BZip2, PPMd, BCJ, BCJ2, Deflate, Deflate64             | Both                | SevenZipArchive | N/A        | SevenZipWriter  |

1. For solid RAR, use `RarReader` or open a `RarArchive` and call `ExtractAllEntries()` to read in order. If you open entries directly from a solid `RarArchive`, open every entry in order and read it to the end, including empty ones. After a partly read or skipped entry, the next one can fail, or return wrong bytes without an error when `CheckCrc` is off.
2. Zip format supports pkware and WinzipAES encryption. Encrypted LZMA entries can be read but not written. Zip64 reading and writing are supported, including writing to non-seekable output streams using 64-bit data descriptors. Set `ZipWriterOptions.UseZip64 = true` (or `ZipWriterEntryOptions.EnableZip64 = true` for individual entries) before writing entries whose compressed or uncompressed sizes may reach 4 GiB. Deflate64, Shrink, Reduce, Implode, and XZ are only supported for reading. ZStandard is supported for reading and writing. See [Zip Format Notes](#zip-format-notes) for details on multi-volume archives and streaming behavior.
3. TAR requires the size before writing file data. Supply the byte count for non-seekable inputs. See [TAR source sizes](TAR_SPEC.md#file-writing).
4. The 7Zip format doesn't allow for reading as a forward-only stream, so 7Zip read support is only through the Archive API. Writing is supported through SevenZipWriter for non-solid archives with LZMA/LZMA2 and requires a seekable output stream. See [7Zip Format Notes](#7zip-format-notes) for details on async extraction behavior.
5. Microsoft cabinets. See [Cab Format Notes](#cab-format-notes).
6. `ReaderFactory` opens a file that is not a compressed TAR as a reader with one entry. See [Single File Notes](#single-file-notes).

`SharpCompress.Detection.ArchiveDetector.DetectArchive(...)` reports which APIs in this table are available through `SharpCompress.Detection.ArchiveDetection.SupportedApis`. Reader-only formats include Ace, Arc, Arj, Cab, and standalone LZW, BZip2, LZip, XZ and Zstandard. Compressed TAR wrappers are detected as a TAR container with an outer compression type and support the Reader API, not the Archive API. Use `SharpCompress.Detection.ArchiveInspector.InspectArchive(...)` when complete archive metadata is required.

### Zip Format Notes

- For a ZIP appended to another file, use `ZipArchive` or `ArchiveFactory.OpenArchive` with seekable input. Single-volume ZIP and ZIP64 readers on the Archive API use the recorded directory offset if valid and can compensate for a prefix when offsets still refer to the original ZIP. This works without `LookForHeader`. For forward-only `ZipReader`, supply input starting at the ZIP data.
- Multi-volume/split ZIP archives require ZipArchive (seekable streams) as ZipReader cannot seek across volume files.
- ZIP/ZIPX companion volumes are discovered with a case-insensitive filename fallback, including on case-sensitive filesystems. An exact generated filename takes precedence; ambiguous fallback matches throw `InvalidFormatException`.
- ZIP writing supports WinZip AES-256 (default with a password), AES-128 and traditional PKWARE encryption (ZipCrypto) with stored, Deflate, BZip2, PPMd and ZStandard entries. WinZip AES writes AE-2 with a zero CRC and an authentication tag. File names and the central directory are not encrypted.
- Encrypted entries written to non-seekable output use data descriptors. ZipCrypto also uses descriptors on seekable output so the password verifier can use the DOS modification time. Reading these entries with `ZipReader` requires seekable input to resolve sizes from the central directory.
- With general purpose flag bit 3 set, a data descriptor follows the entry data. When the local header has zero sizes and the reader has no central directory information, `ZipReader` initially reports `Size` and `CompressedSize` as 0 and `Crc` as `null`. Advancing to the next entry reads the descriptor. Use `ZipArchive` for sizes up front.
- WinZip AES authentication (HMAC-SHA1-80 over ciphertext) is verified independently of `CheckCrc`. Incorrect tags throw `InvalidFormatException`; truncated ciphertext or tags throw `IncompleteArchiveException`. Reading an entry to completion or disposing its stream verifies authentication.
- ZipReader processes entries from LocalEntry headers (which include directory entries ending with `/`) and intentionally skips DirectoryEntry headers from the central directory, as they are redundant in streaming mode - all entry data comes from LocalEntry headers which ZipReader has already processed.
- Streaming reads honor local-header ZIP64 metadata when reading data descriptors, using 8-byte sizes even for small entries or sizes whose low word equals a record signature. When that metadata is absent, legacy 32-/64-bit descriptor detection is retained. Descriptor size words are values, not ZIP64 sentinels.
- ZIP supports ZStandard for reading and writing. Tar.Zstandard support is read/decompress only.

### Rar Format Notes

- RAR 7.22 solid archives using RAR5 compression version 0 have been tested with a 1 MiB dictionary through both read APIs. The default RAR5 dictionary limit is 64 MiB. Version 1 compression and its extended dictionary fields are unsupported.

- RAR 2.9 extraction supports built-in filters only. Custom RAR VM programs raise `NotSupportedException`.
- [Entry checksum validation](API.md#rar-entry-integrity) covers encrypted RAR 2.9–4.x files by default. Encrypted RAR5 files skip payload checksum validation.

- RAR4 DOS timestamps are local times. Extended records restore odd seconds and fractions to 100 ns precision. RAR5 Unix timestamps and Windows file times are stored in UTC and returned in local time. Nanoseconds are truncated to the nearest lower `DateTime` tick (100 ns).
- RAR5 encrypted headers and data accept KDF counts from 0 through 24 (the binary logarithm of the PBKDF2 iteration count), matching UnRAR's acceptance limit. Larger counts are rejected before key derivation.
- RAR companion filenames use the same exact-match-first, case-insensitive fallback as ZIP, with ambiguous fallback matches rejected.
- Packed data that ends before the size in the file header throws `IncompleteArchiveException`. Encrypted ciphertext must also contain complete AES blocks; otherwise reads throw `InvalidFormatException`. Both apply to synchronous and asynchronous reads. A file split across volumes is one ciphertext, so its parts can end inside a block.
- For a file split across volumes, the header in the last volume can hold the whole-file CRC; checksums in earlier headers cover only the packed data in their own volume. When the whole-file CRC is present, `RarArchive` entries and the reader returned by `RarArchive.ExtractAllEntries()` report it immediately. A `RarReader` opened on the volume streams can report it once the entry has been extracted or skipped. Before then, or if the last header has no CRC, `Entry.Crc` is `null`.

### Cab Format Notes

- Folders with LZX or Quantum compression are listed, but opening one of their entries throws `NotSupportedException`.
- The reader opens one cabinet at a time. Split files and blocks that continue into another cabinet throw `MultiVolumeExtractionException`. Even a complete file can depend on data or compression history from an earlier cabinet. Only extract files whose folder data is available in the current cabinet.
- MSZIP uses DEFLATE with history shared across blocks. Entries report `CompressionType.Deflate`.
- Entries are returned in the order of their data, which can differ from the order in the file table.
- Skipped entries are only decompressed if a later entry of the same folder is read.
- When multiple entries share data, the reader caches the first copy as it is read. Disposing a partially read entry completes the copy unless the reader is cancelled or faulted. Files up to 1 MiB use memory. Larger shared files require writable temporary storage and enough disk space for one copy. The reader deletes the temporary file when it advances past the group or is disposed.
- The decoder verifies nonzero block checksums even when `CheckCrc` is disabled. Cabinets have no per-file checksum, so `Crc` is `null`. `CompressedSize` is zero because the files of a folder are compressed together.
- InstallShield files with the extension `.cab` are a different format and are not supported.

### 7Zip Format Notes

A 7z folder is a compression unit that can contain data for several files.
The sequential readers returned by `ExtractAllEntries()` and
`ExtractAllEntriesAsync()` both reuse the decoder stream across files in
the same folder. Finish each entry before advancing. Moving to a different
folder or disposing the reader releases that stream. See
[7z decoder lifetime](API.md#7z-decoder-lifetime).

Entry streams check each entry's stored CRC once the entry has been read to
its end, unless `ReaderOptions.CheckCrc` is `false`. Extraction then
doesn't compute the CRC again. See [7z entry integrity](API.md#7z-entry-integrity).

### XZ Format Notes

- XZ is a container format around LZMA2-compressed blocks, not just raw LZMA/LZMA2 data.
- Besides LZMA2, blocks can use the Delta filter and the BCJ filters for x86, PowerPC, IA-64, ARM, ARM-Thumb, ARM64, SPARC and RISC-V.
- XZ BCJ filters require the default start offset. SharpCompress rejects blocks that explicitly store a four-byte BCJ start offset, even if its value is zero.
- XZ streams can include per-block integrity checks selected by the stream header: CRC32, CRC64/XZ, SHA-256, or none. SharpCompress validates these checks while reading XZ blocks.
- An XZ file can hold several concatenated streams with Stream Padding between them. `XZStream` reads all of them. Other data after the last stream is ignored.
- Raw LZMA/LZMA2 decoding does not provide the same container-level CRC validation; it only validates what the decoder format itself can detect, such as malformed compressed data or invalid end markers.

### LZip Format Notes

- An LZip file can hold several members, for example when `plzip` or `tarlz` made it. `LZipStream` reads all of them. Other data after the last member is ignored.
- `LZipStream` compresses with a 104 KiB dictionary by default. `LZipStream.Create` and `LZipStream.CreateAsync` have overloads that take a dictionary size from 4 KiB to 512 MiB. To read a file with a dictionary over 64 MiB, raise `DictionarySizeLimits.Lzma` first.

## Compressed TAR streams

`ReaderFactory` can read one TAR archive split across concatenated GZip members,
BZip2 streams (including `pbzip2` output), LZip members or XZ streams. A boundary may occur
inside a TAR header or file. TAR end markers still end the archive.
On forward-only input the GZip bytes needed to recognize the TAR header must
fit in the detection buffer. If a `.tar.gz` opens as standalone GZip, try a
larger `ReaderOptions.RewindableBufferSize`. See [TAR detection](TAR_SPEC.md).

## GZip Members

A GZip file can consist of several members, one after another, for example when files are joined with `cat` or written by `bgzip`. `GZipStream` and the reader and archive APIs read all members as one stream, and a flat `.gz` file still has a single entry. Data after the last member, such as padding, is ignored unless it starts with the GZip magic bytes `1F 8B`.

- On seekable input, `Entry.Size` and `Entry.Crc` come from the last eight bytes of the file. When the file ends at a member trailer, these give that member's size modulo 2³² and CRC. Trailing padding can make both values misleading. On non-seekable input, `Entry.Size` is zero and `Entry.Crc` is `null`.
- `GZipStream` checks each member's CRC and size. Read to the end and dispose the stream to check the final trailer. For flat `.gz` files, `ReaderOptions.CheckCrc` (enabled by default) checks each member during direct reads and extraction.
- For flat `.gz` files, SharpCompress uses its built-in DEFLATE decoder even when `SystemDeflateCompressionProvider` is configured. This lets it find each member's trailer on both seekable and forward-only streams.
- Compressed data that ends early throws `IncompleteArchiveException`. A missing or cut trailer is reported only when `CheckCrc` is enabled. All data has then been returned, but nothing confirms it.
- Other custom DEFLATE decoders may return only the first member. Even checked extraction can silently return partial data if the first and last members have the same CRC and size. Use the built-in decoder for concatenated files.

## Truncated LZW Files

A `.Z` file stores no length, checksum or end marker. If it is cut, `LzwReader` and `LzwStream` return the data up to that point and report no error. Compare the size or a hash from another source when this matters. LZW compressed TAR files are not affected, because TAR headers store each entry size.

## Single File Notes

`.bz2`, `.lz`, `.xz` and `.zst` files hold one file without its name:

- `Key` is the name of the source file without the extension, or `data` if the source is not a file. The rules are the same as for [GZip](USAGE.md#gzip-entry-names-and-trailers).
- `Size` and `CompressedSize` are zero and `Crc` is `null`, because the formats don't tell them up front.
- All concatenated streams of a file are read as one entry.
- Checksums are verified while the entry is read, also when `CheckCrc` is disabled. A Zstandard file may have none.

## Compression Streams

For those who want to directly compress/decompress bits. The single file formats are represented here as well. However, BZip2, LZip and XZ have no metadata (GZip has a little) so using them without something like a Tar file makes little sense.

| Compressor      | Compress/Decompress |
| --------------- | ------------------- |
| BZip2Stream     | Both                |
| GZipStream      | Both                |
| DeflateStream   | Both                |
| Deflate64Stream | Decompress          |
| LZMAStream      | Both                |
| PPMdStream      | Both                |
| LzwStream       | Decompress          |
| ADCStream       | Decompress          |
| LZipStream      | Both                |
| XZStream        | Decompress          |
| ZStandard CompressionStream/DecompressionStream | Both                |

## Archive Formats vs Compression

Sometimes the terminology gets mixed.

### Compression

DEFLATE, LZMA are pure compression algorithms

### Formats

Formats like Zip, 7Zip, Rar are archive formats only. They use other compression methods (e.g. DEFLATE, LZMA, etc.) or propriatory (e.g RAR)

### Overlap

GZip, BZip2, LZip, XZ, LZW, and ZStandard are single file or compression wrapper formats. The overlap in the API happens because Tar uses these formats as "compression" methods and the API tries to hide this a bit.

`ArchiveType` represents archive containers exposed by the high-level APIs (`Rar`, `Zip`, `Tar`, `SevenZip`, `GZip`, `Arc`, `Arj`, `Ace`, `Lzw`, and `Cab`) and the other single file formats (`BZip2`, `LZip`, `Xz`, and `ZStandard`). `CompressionType` has the last four as well, for the compression of an entry: a `.tar.xz` is `ArchiveType.Tar` with `CompressionType.Xz`, a plain `.xz` is `ArchiveType.Xz`.
