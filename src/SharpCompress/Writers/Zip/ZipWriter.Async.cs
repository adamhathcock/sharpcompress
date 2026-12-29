using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;
using SharpCompress.Services;

namespace SharpCompress.Writers.Zip;

public partial class ZipWriter
{
    private const int HeaderBlockSize = 4096;
    private const int DirectoryBlockSize = 64 * 1024;

    // Leave room for a typical last record so crossing the threshold doesn't
    // force a second rental and a tiny trailing write for almost every batch.
    private const int DirectoryBatchSize = DirectoryBlockSize - 1024;
    private PooledMemoryStream? headerBuffer;

    /// <summary>
    /// Asynchronously disposes the writer, writing the ZIP central directory and end record.
    /// </summary>
    public override async ValueTask DisposeAsync()
    {
        if (_isDisposed)
        {
            return;
        }
        GC.SuppressFinalize(this);
        _isDisposed = true;

        ReleaseHeaderBuffer();
        var output = OutputStream.NotNull();
        try
        {
            // Only stage one batch plus the record that crosses the threshold.
            // The ZIP64 locator and end record still need the full directory size.
            using var batch = new PooledMemoryStream(0, DirectoryBlockSize);
            ulong size = 0;
            foreach (var entry in entries)
            {
                size += entry.Write(batch);
                if (batch.Length >= DirectoryBatchSize)
                {
                    await batch.WriteToAsync(output, CancellationToken.None).ConfigureAwait(false);
                    batch.SetLength(0);
                }
            }

            WriteEndRecord(batch, size);
            await batch.WriteToAsync(output, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            await output.DisposeAsync().ConfigureAwait(false);
        }
        // base.DisposeAsync() is a no-op since _isDisposed is already set
        await base.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Writes an entry to the ZIP archive.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async ValueTask WriteAsync(
        string filename,
        Stream source,
        DateTime? modificationTime,
        CancellationToken cancellationToken = default
    )
    {
#if !SYNC_ONLY
        cancellationToken.ThrowIfCancellationRequested();
#endif
        await WriteAsync(
                filename,
                source,
                new ZipWriterEntryOptions { ModificationDateTime = modificationTime },
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Writes an entry to the ZIP archive with specified options.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public async ValueTask WriteAsync(
        string entryPath,
        Stream source,
        ZipWriterEntryOptions zipWriterEntryOptions,
        CancellationToken cancellationToken = default
    )
    {
#if !SYNC_ONLY
        cancellationToken.ThrowIfCancellationRequested();
#endif
        await using var output = await WriteToStreamAsync(
                entryPath,
                zipWriterEntryOptions,
                cancellationToken
            )
            .ConfigureAwait(false);
        var progressStream = WrapWithProgress(source, entryPath);
        await progressStream
            .CopyToAsync(output, WriterOptions.BufferSize, cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask<ZipWritingStream> WriteToStreamAsync(
        string entryPath,
        ZipWriterEntryOptions options,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        options.ValidateWithFallback(compressionType, compressionLevel);
        var compression = ToZipCompressionMethod(options.CompressionType ?? compressionType);

        entryPath = NormalizeFilename(entryPath);
        options.ModificationDateTime ??= LibraryDefaults.Time.GetLocalDateTime();
        options.EntryComment ??= string.Empty;
        var entry = new ZipCentralDirectoryEntry(
            compression,
            entryPath,
            (ulong)streamPosition,
            WriterOptions.ArchiveEncoding
        )
        {
            Comment = options.EntryComment,
            HostSystem = options.HostSystem,
            ExternalAttributes = options.ExternalAttributes
                ?? ZipCentralDirectoryEntry.DefaultExternalAttributes,
            ModificationTime = options.ModificationDateTime,
            EncryptionType = encryptionType,
        };

        var useZip64 = isZip64;
        if (options.EnableZip64.HasValue)
        {
            useZip64 = options.EnableZip64.Value;
        }

        var headersize = (uint)
            await WriteHeaderAsync(
                    entry,
                    useZip64,
                    usesDataDescriptor: !OutputStream.NotNull().CanSeek,
                    cancellationToken
                )
                .ConfigureAwait(false);
        streamPosition += headersize;
        return await ZipWritingStream
            .CreateAsync(
                this,
                OutputStream.NotNull(),
                entry,
                compression,
                options.CompressionLevel ?? compressionLevel,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    private async ValueTask<int> WriteHeaderAsync(
        ZipCentralDirectoryEntry entry,
        bool useZip64,
        bool usesDataDescriptor,
        CancellationToken cancellationToken
    )
    {
        var buffer = headerBuffer ??= new PooledMemoryStream(0, HeaderBlockSize);
        try
        {
            var result = WriteHeader(buffer, entry, useZip64, usesDataDescriptor);
            await buffer
                .WriteToAsync(OutputStream.NotNull(), cancellationToken)
                .ConfigureAwait(false);
            return result;
        }
        finally
        {
            if (buffer.Capacity > HeaderBlockSize)
            {
                ReleaseHeaderBuffer();
            }
            else
            {
                buffer.SetLength(0);
            }
        }
    }

    /// <summary>
    /// Writes a directory entry to the ZIP archive.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async ValueTask WriteDirectoryAsync(
        string directoryName,
        DateTime? modificationTime,
        CancellationToken cancellationToken = default
    )
    {
#if !SYNC_ONLY
        cancellationToken.ThrowIfCancellationRequested();
#endif

        var options = new ZipWriterEntryOptions
        {
            CompressionType = CompressionType.None,
            ModificationDateTime = modificationTime,
        };
        await WriteDirectoryEntryAsync(directoryName, options, cancellationToken)
            .ConfigureAwait(false);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal async ValueTask WriteDirectoryEntryAsync(
        string directoryName,
        ZipWriterEntryOptions options,
        CancellationToken cancellationToken
    )
    {
        var normalizedName = NormalizeDirectoryName(directoryName);
        if (string.IsNullOrEmpty(normalizedName))
        {
            return;
        }

        var compression = ZipCompressionMethod.None;

        options.ModificationDateTime ??= LibraryDefaults.Time.GetLocalDateTime();
        options.EntryComment ??= string.Empty;

        var entry = new ZipCentralDirectoryEntry(
            compression,
            normalizedName,
            (ulong)streamPosition,
            WriterOptions.ArchiveEncoding
        )
        {
            Comment = options.EntryComment,
            HostSystem = options.HostSystem,
            ExternalAttributes = options.ExternalAttributes
                ?? ZipCentralDirectoryEntry.DefaultExternalAttributes,
            ModificationTime = options.ModificationDateTime,
            Crc = 0,
            Compressed = 0,
            Decompressed = 0,
        };

        var useZip64 = isZip64;
        if (options.EnableZip64.HasValue)
        {
            useZip64 = options.EnableZip64.Value;
        }

        var headersize = (uint)
            await WriteHeaderAsync(entry, useZip64, usesDataDescriptor: false, cancellationToken)
                .ConfigureAwait(false);
        streamPosition += headersize;
        entries.Add(entry);
    }
}
