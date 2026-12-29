# Archive timestamps

SharpCompress returns **local time** (`DateTimeKind.Local`) for recorded entry
timestamps and `null` for missing ones. This applies to archive and reader entries,
including entries added to a writable archive before saving. `GZipStream.LastModified`
follows the same rule after reading the header.

The distinction on disk matters when moving an archive between time zones:

- **Unix time and Windows FILETIME** identify a UTC instant. A file saved at
  12:00 UTC appears as 17:30 in UTC+05:30 and 04:00 in UTC−08:00.
- **DOS time** stores a wall clock without an offset. A stored 12:00 appears as
  12:00 in both zones. The original UTC instant cannot be recovered from that
  value alone.

## Format comparison

The entry columns below use **M** = `LastModifiedTime`, **C** = `CreatedTime`,
**A** = `LastAccessedTime`, and **R** = `ArchivedTime`. They list the fields
SharpCompress reads when present. Writers accept a modification time only.

| Format / field | Stored time | Entry fields (local) | Precision on read | SharpCompress writer |
| --- | --- | --- | --- | --- |
| GZip `MTIME` | Unsigned 32-bit Unix seconds, UTC | M | 1 second | UTC seconds; defaults to current time |
| TAR (USTAR / GNU) | Unix seconds, UTC | M | 1 second | UTC seconds; defaults to Unix epoch |
| TAR PAX `mtime` | Decimal Unix seconds, UTC | M | Fractional seconds, subject to parser and runtime rounding | Reads PAX overrides; writes standard TAR time |
| ZIP DOS header | Local wall time | M | 2 seconds | Local time; defaults to current time |
| ZIP extended timestamp (`UT`, `0x5455`) | Signed 32-bit Unix seconds, UTC | M, A, C | 1 second | Reads only; writes DOS time |
| ZIP NTFS (`0x000A`) | Windows FILETIME, UTC | M, A, C | 100 ns | Reads only; writes DOS time |
| 7Zip | Windows FILETIME, UTC | M, C, A | 100 ns | UTC FILETIME; omits missing times |
| RAR4 | Local DOS time, optional extensions | M, C, A, R | 2 seconds; extensions restore odd seconds and up to 100 ns precision | Read only |
| RAR5 Unix | Unsigned Unix seconds, UTC; optional nanoseconds | M, C, A | 1 second or fractions truncated to 100 ns | Read only |
| RAR5 Windows | Windows FILETIME, UTC | M, C, A | 100 ns | Read only |
| ARC | Local DOS time | M | 2 seconds | Read only |
| ACE | Local DOS time | M | 2 seconds | Read only |
| CAB | Local DOS time | M | 2 seconds | Read only |
| ARJ Unix / NeXT | Unsigned 32-bit Unix seconds, UTC | M, A, C | 1 second | Read only |
| ARJ other hosts | Local DOS time | M, A, C | 2 seconds | Read only |
| LZW, BZip2, LZip, XZ, Zstandard | No native file timestamp | None | — | No timestamp |

Compressed TAR entries use the inner TAR timestamps. For example, the outer
GZip header in a `.tar.gz` file describes the compressed stream, not each file.

## Missing values and precision

- [GZip](https://www.rfc-editor.org/rfc/rfc1952#section-2.3.1) reserves `MTIME = 0`
  for an unavailable time. The Unix epoch and dates outside the unsigned range
  therefore read back as `null`. In TAR and ZIP `UT`, zero is the Unix epoch.
- ZIP selects each time independently: a valid [NTFS FILETIME](https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT)
  takes precedence over the [Unix field](https://libzip.org/specifications/extrafld.txt),
  then the DOS header supplies modification time only. Zero or out-of-range NTFS
  times are ignored. `ZipArchive` reads the central directory; `ZipReader` reads
  local headers. A central `UT` field often contains only M even when the local
  header includes A and C.
- Missing or invalid DOS dates yield `null` on entries. The non-nullable ACE
  and ARJ header properties retain `DateTime.MinValue` for invalid DOS dates.
  ZIP writers clamp dates to 1980–2107 and drop odd seconds and fractions.
- GNU TAR can encode times outside the USTAR octal range using base-256.
  USTAR writing rejects times outside its range. A `DateTime` tick is 100 ns;
  no entry property can represent finer precision.

## Writing and upgrading

Pass a `DateTime` with `Kind` set to `Utc` for a known instant. `Local` and
`Unspecified` both mean local wall time. SharpCompress converts to the format's
storage convention once. With `PreserveFileTime` enabled, extraction applies
available timestamps through the file system's UTC properties.

Earlier versions interpreted `Unspecified` as UTC in GZip and ZIP. If a value
already contains UTC clock readings but lacks a kind, mark it explicitly with
`DateTime.SpecifyKind(value, DateTimeKind.Utc)` before writing. This labels the
existing clock readings without shifting them.

GZip, RAR5 Unix and ZIP access/creation timestamps previously returned UTC;
ACE and DOS-based ARJ returned `Unspecified`. To compare instants from
UTC-based fields, use `entry.LastModifiedTime?.ToUniversalTime()` rather than
relabeling a returned local value. 7Zip creation and access times and ZIP NTFS
times can now be present where older versions returned `null` or a DOS fallback.
