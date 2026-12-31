# Security policy

> [!WARNING]
> **Do not use SharpCompress 1.0.0.** This [NuGet package](https://www.nuget.org/packages/SharpCompress/1.0.0)
> is unlisted and deprecated for critical bugs. Despite its higher version number,
> it predates current releases and has known security issues.

## Supported versions

Security fixes target the latest release line. Backports to older releases
are not guaranteed. Check the [security advisories](https://github.com/adamhathcock/sharpcompress/security/advisories)
for affected versions, patched packages, and any required configuration.
Fixes may be available in a prerelease before the next stable release.

## Reporting a vulnerability

[Report a vulnerability privately on GitHub](https://github.com/adamhathcock/sharpcompress/security/advisories/new).
Please keep security reports out of public issues and pull requests.

Include the SharpCompress package version, runtime and operating system,
archive format, API calls, and observed impact. If possible, provide a minimal
example that reproduces the problem without exposing sensitive data.

## Extracting untrusted archives

Set `ExtractionOptions.MaxEntryBytes` and `MaxTotalBytes` to limit the output
of each entry and the combined output of a single extraction call. Both are
unlimited by default. These limits count bytes copied to the destination.
They do not bound decoder CPU time, memory, or temporary storage.

For untrusted 7z archives, leave `ReaderOptions.EnableParallelism` disabled
(the default) to avoid buffering decoded folders in temporary files. If you
enable it, `ReaderOptions.MaxSevenZipParallelFolderBytes` limits each such
file to 256 MiB by default. See the [usage guide](docs/USAGE.md#limit-output-when-extracting-untrusted-archives)
for examples.
