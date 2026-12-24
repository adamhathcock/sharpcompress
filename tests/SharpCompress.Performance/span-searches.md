# Choosing a search for buffered data

Start with the parsing rule. Can the implementation skip a run of values without
changing decoder state, validating each value or consuming more input? If so,
search the initialized part of the buffer and process the next match.

| What ends the run? | First option to measure | Example |
| --- | --- | --- |
| One value | `IndexOf(value)` | RAR E8, a NUL terminator or a path separator |
| Either of two or three values | `IndexOfAny(a, b)` or `IndexOfAny(a, b, c)` | x86 E8/E9, BCJ2 E8/E9/0F |
| A complete sequence | `IndexOf(sequence)` or `LastIndexOf(sequence)` | ZIP end-of-directory signature |
| The first value outside a set | `IndexOfAnyExcept` where supported | A nonzero byte in a long padding region |
| A larger, frequently reused set | Cached `SearchValues<T>` on supported targets | Measure creation separately and retain a portable fallback |
| An aligned instruction or a state-dependent condition | Keep the scalar loop as the baseline | RISC-V halfwords or a decoder updating probabilities |

Use the fixed-arity overloads for small sets. A search result is relative to
the slice and `-1` means no match. Check that case before adding the slice
offset. Advance past the matched value or consumed operand before searching
again. Preserve incomplete instructions and delimiters across refills.

## What measurements established

- [XZ and 7Zip x86 BCJ](decoder-results.md#bcj-searches-and-synchronous-span-io)
  share a search for E8/E9. Searching again immediately after every operand
  tripled time on one dense pattern. Short scalar scans closed that gap.
- [RAR and BCJ2](decoder-results.md#indexofany-follow-up-rar-and-bcj2)
  benefit from skipping literal runs. RAR selects the search by filter mode.
  BCJ2 carries the previous byte across refills and limits input by the maximum
  five output bytes per main-stream byte. Its measured change also removed
  the byte iterator, so the results cover both changes together.
- **Keep RISC-V aligned.** Searching for EF/17/97 improved random input by
  44% but increased time by up to 138% on dense input. Odd-offset matches
  are common enough to matter. See the same report for the rejected trial.

## Next candidates, in suggested order

These come from a source review. None has a measured gain yet. Paths below
are relative to `src/SharpCompress`.

1. **BZip2 block sorting** — `Compressors/BZip2/CBZip2OutputStream.cs`.
   After sorting, try `zptr.AsSpan(0, last + 1).IndexOf(0)` for `origPtr`.
   Keep the existing missing-value failure. Test first, middle and last
   matches, reused blocks and full compression time. The move-to-front code
   already switches between scalar moves and `IndexOf` for larger alphabets.
2. **TAR long paths** — `Common/Tar/Headers/TarHeader.cs` and `.Async.cs`.
   Walk `/` matches with `IndexOf` and track the last prefix fitting 155
   encoded bytes. This could remove the separator list and second traversal.
   Check multibyte encodings, trailing slashes, the 100-byte name limit and
   paths without a valid split. Measure allocations and writer throughput.
3. **ARJ main header** — `Common/Arj/Headers/ArjMainHeader.cs`.
   Find NUL in the existing buffer. The local string reader also copies the
   remainder into a local variable that the caller never sees. Measure that
   deletion separately. Preserve byte-to-character mapping, empty fields
   and missing-terminator behavior for both name and comment.
4. **RAR4 Unicode names** — `Common/Rar/Headers/FileHeader.cs` and
   `.Async.cs`. Search the actual bytes read for NUL. Distinguish a missing
   separator from one at position zero and preserve the fallback encoding.
   Test truncated names and archives with many small entries.
5. **7Zip UTF-16 names** — `Common/SevenZip/DataReader.cs`, `ReadString`.
   Consider searching complete 16-bit units for zero in contiguous ranges.
   A byte search for `00 00` can match across characters. Preserve alignment
   relative to the starting offset, pooled block boundaries, the offset after
   the terminator and the exception for truncated input.

## Cases to leave alone without further evidence

- `Common/DirectoryManagement.cs` already uses `IndexOfAny` for separators.
  `IO/SeekableSignatureScanner.cs` searches one leading byte and then verifies
  the signature. TAR PAX parses space and equals in different fields.
- GZip name and comment readers consume forward-only streams. A bulk read
  needs a way to replay bytes after the terminator. RLE90 also needs to
  preserve pending repeats and escape state across output boundaries.
- ZIP descriptor validation checks just 12 or 20 bytes. Measure the whole
  operation before adding a target-specific `IndexOfAnyExcept` path.

## Repeat the source review

Run from the repository root. Inspect the surrounding loop, including sync
and async implementations. The patterns are starting points, not an exhaustive
parser. The last two omit the generated Zstandard port.

```sh
rg -n 'IndexOf(Any|AnyExcept)?\(|LastIndexOf|SearchValues|ContainsAny' src/SharpCompress
rg -n 'while \(.*\[|for \(.*\[.*(==|!=)|if \(.*\[\w+\] (==|!=)' src/SharpCompress -g '*.cs' -g '!**/ZStandard/**'
rg -n 'TerminatedString|ReadUntil|ReadString\(|IsDirectorySeparator|== .+ \|\| .+ ==' src/SharpCompress -g '*.cs' -g '!**/ZStandard/**'
```

Follow the [performance decision rules](allocation-guidelines.md#decision-rules-for-each-change).
Compare real fixtures, no matches, early and late matches, consecutive
matches, short gaps and random data. Include tiny slices, nonzero offsets,
short reads and split delimiters. Verify output and source position outside
timing. Record both the isolated search and the enclosing operation; a faster
scan may make little difference to total extraction or compression time.
