# SharpCompress

SharpCompress is a compression library in pure C# for .NET Framework 4.8, .NET Standard 2.0/2.1, .NET 8.0, and .NET 10.0 that can unrar, un7zip, unzip, untar, unbzip2, ungzip, unlzip, unxz, unzstd, unarc, unarj, unace, unlzw, and uncab with forward-only reading and file random access APIs. Write support for zip, tar, bzip2, gzip, lzip, zstandard compression streams, and 7zip archives is implemented.

The major feature is support for non-seekable streams so large files can be processed on the fly (i.e. download stream).

**NEW:** All I/O operations now support async/await for improved performance and scalability. See the [USAGE.md](docs/USAGE.md#async-examples) for examples.

GitHub Actions Build -
[![SharpCompress](https://github.com/adamhathcock/sharpcompress/actions/workflows/nuget-release.yml/badge.svg)](https://github.com/adamhathcock/sharpcompress/actions/workflows/nuget-release.yml)
[![Static Badge](https://img.shields.io/badge/API%20Docs-DNDocs-190088?logo=readme&logoColor=white)](https://dndocs.com/d/sharpcompress/api/index.html)

## Need Help?

> [!WARNING]
> **Do not use SharpCompress 1.0.0.** This older NuGet package is unlisted and deprecated for critical bugs.

For security concerns, see the [security policy](SECURITY.md) and [report vulnerabilities privately](https://github.com/adamhathcock/sharpcompress/security/advisories/new).
For other issues, [open a GitHub issue](https://github.com/adamhathcock/sharpcompress/issues/new).

Check the [Supported Formats](docs/FORMATS.md), [API Reference](docs/API.md), and [Basic Usage](docs/USAGE.md).
Upgrading from 0.50? Start with the [0.51 release notes](docs/RELEASE_NOTES.md#051)
and [migration guide](docs/API_CHANGES_0.50_TO_0.51.md). Rebuild applications that
use `IEntry.Crc` and move `CheckCrc` from `ExtractionOptions` to `ReaderOptions`.

## Custom Compression Providers

Use `ReaderOptions.Providers` or `WriterOptions.Providers` to [replace individual codecs](docs/USAGE.md#custom-compression-providers).
When reading standalone `.gz` files, SharpCompress uses its built-in DEFLATE
decoder in place of `SystemDeflateCompressionProvider` so it can read
[all GZip members](docs/FORMATS.md#gzip-members).

## Recommended Formats

In general, I recommend GZip (Deflate)/BZip2 (BZip)/LZip (LZMA) as the simplicity of the formats lend to better long term archival as well as the streamability. Tar is often used in conjunction for multiple files in a single archive (e.g. `.tar.gz`)

Zip uses Deflate by default and supports a variety of compression methods. You can [write password-protected ZIP files](docs/USAGE.md#write-a-password-protected-zip) with WinZip AES or legacy ZipCrypto.

RAR is not recommended as it's a proprietary format and the compression is closed source. Use Tar/LZip for LZMA

7Zip and XZ both are overly complicated. 7Zip does not support streamable formats. XZ has known holes explained here: (http://www.nongnu.org/lzip/xz_inadequate.html) Use Tar/LZip for LZMA compression instead.

ZStandard is an efficient format that works well for streaming with a flexible compression level to tweak the speed/performance trade off you are looking for.

## A Simple Request

Hi everyone. I hope you're using SharpCompress and finding it useful. Please give me feedback on what you'd like to see changed especially as far as usability goes. New feature suggestions are always welcome as well. I would also like to know what projects SharpCompress is being used in. I like seeing how it is used to give me ideas for future versions. Thanks!

Please do not email me directly to ask for help. If you think there is a real issue, please report it here.

## Want to contribute?

See the [contributing guide](CONTRIBUTING.md) for branch selection, build instructions, and pull request guidelines.

The [0.51 stabilization roadmap](docs/roadmap.md)
lists open questions, existing tests and what to verify. If your idea spans
formats or affects shared streams, please share the proposed behavior and
how you'll test it before starting implementation.

## Notes

The default `DeflateCompressionProvider` now uses a **64 KiB compression-output buffer** (previously 16 KiB) to reduce downstream writes. This adds 48 KiB per active compressor. Decompression buffers and directly constructed `DeflateStream` defaults remain unchanged at 16 KiB.

XZ implementation based on: https://github.com/sambott/XZ.NET by @sambott

XZ BCJ filters support contributed by Louis-Michel Bergeron, on behalf of aDolus Technology Inc. - 2022

7Zip implementation based on: https://code.google.com/p/managed-lzma/

Zstandard implementation from: https://github.com/oleg-st/ZstdSharp

LICENSE
Copyright (c) 2000 - 2011 The Legion Of The Bouncy Castle (http://www.bouncycastle.org)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
