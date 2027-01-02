using System;
using System.IO;
using SharpCompress.Common;
using SharpCompress.Common.Tar;
using SharpCompress.Common.Tar.Headers;
using SharpCompress.Compressors;
using SharpCompress.IO;
using SharpCompress.Providers;

namespace SharpCompress.Writers.Tar;

public partial class TarWriter : AbstractWriter
{
    private readonly bool _finalizeArchiveOnClose;
    private readonly TarHeaderWriteFormat _headerFormat;
    private byte[]? _headerBuffer;

    private byte[] HeaderBuffer => _headerBuffer ??= new byte[TarHeader.BLOCK_SIZE];

    public TarWriter(Stream destination, TarWriterOptions options)
        : base(ArchiveType.Tar, GetEffectiveOptions(options))
    {
        _finalizeArchiveOnClose = options.FinalizeArchiveOnClose;
        _headerFormat = options.HeaderFormat;

        InitializeStream(CreateOutputStream(destination, options));
    }

    internal TarWriter(Stream destination, TarWriterOptions options, bool streamIsPrepared)
        : base(ArchiveType.Tar, GetEffectiveOptions(options))
    {
        _finalizeArchiveOnClose = options.FinalizeArchiveOnClose;
        _headerFormat = options.HeaderFormat;

        InitializeStream(streamIsPrepared ? destination : CreateOutputStream(destination, options));
    }

    private static TarWriterOptions GetEffectiveOptions(TarWriterOptions options) =>
        options with
        {
            CompressionType = CompressionType.None,
            LeaveStreamOpen = false,
        };

    private static Stream CreateOutputStream(Stream destination, TarWriterOptions options)
    {
        if (options.LeaveStreamOpen)
        {
            destination = SharpCompressStream.CreateNonDisposing(destination);
        }

        var providers = options.Providers;
        return options.CompressionType switch
        {
            CompressionType.None => destination,
            CompressionType.BZip2 => providers.CreateCompressStream(
                CompressionType.BZip2,
                destination,
                options.CompressionLevel
            ),
            CompressionType.GZip => providers.CreateCompressStream(
                CompressionType.GZip,
                destination,
                options.CompressionLevel
            ),
            CompressionType.LZip => providers.CreateCompressStream(
                CompressionType.LZip,
                destination,
                options.CompressionLevel
            ),
            _ => throw new InvalidFormatException(
                "Tar does not support compression: " + options.CompressionType
            ),
        };
    }

    /// <summary>
    /// Writes a seekable source using its full length. Rewind it first or use the
    /// overload with an explicit byte count to write from a nonzero position.
    /// </summary>
    public override void Write(string filename, Stream source, DateTime? modificationTime) =>
        Write(filename, source, modificationTime, null);

    private string NormalizeFilename(string filename) =>
        Utility.NormalizeTarOrZipEntryName(filename);

    private string NormalizeDirectoryName(string directoryName)
    {
        directoryName = NormalizeFilename(directoryName);
        // Ensure directory name ends with '/' for tar format
        if (!string.IsNullOrEmpty(directoryName) && !directoryName.EndsWith('/'))
        {
            directoryName += '/';
        }
        return directoryName;
    }

    public override void WriteDirectory(string directoryName, DateTime? modificationTime) =>
        WriteDirectory(directoryName, modificationTime, null);

    internal void WriteDirectory(
        string directoryName,
        DateTime? modificationTime,
        TarEntryMetadata? metadata
    )
    {
        var normalizedName = NormalizeDirectoryName(directoryName);
        if (string.IsNullOrEmpty(normalizedName))
        {
            return; // Skip empty or root directory
        }

        var header = new TarHeader(WriterOptions.ArchiveEncoding, _headerFormat);
        header.LastModifiedTime = modificationTime ?? TarHeader.EPOCH;
        header.Name = normalizedName;
        header.Size = 0;
        header.EntryType = EntryType.Directory;
        header.Metadata = metadata;
        header.Write(OutputStream.NotNull(), HeaderBuffer);
    }

    /// <summary>
    /// Writes <paramref name="size"/> bytes starting at the current source position.
    /// A null size uses the full stream length and requires a seekable source.
    /// </summary>
    /// <exception cref="ArchiveOperationException">
    /// The source is too short. If the source ends early during the copy,
    /// discard the output because the header has already been written.
    /// </exception>
    public void Write(string filename, Stream source, DateTime? modificationTime, long? size) =>
        Write(filename, source, modificationTime, size, null);

    internal void Write(
        string filename,
        Stream source,
        DateTime? modificationTime,
        long? size,
        TarEntryMetadata? metadata,
        TarHeader? link = null
    )
    {
        var realSize = GetSourceSize(filename, source, size);

        var header = new TarHeader(WriterOptions.ArchiveEncoding, _headerFormat);

        header.LastModifiedTime = modificationTime ?? TarHeader.EPOCH;
        header.Name = NormalizeFilename(filename);
        header.Size = realSize;
        header.Metadata = metadata;
        SetEntryType(header, link);
        header.Write(OutputStream.NotNull(), HeaderBuffer);
        var progressStream = WrapWithProgress(source, filename);
        var written = progressStream.TransferTo(
            OutputStream.NotNull(),
            realSize,
            WriterOptions.BufferSize
        );
        ThrowIfShort(filename, written, realSize);
        PadTo512(written);
    }

    private static long GetSourceSize(string filename, Stream source, long? size)
    {
        if (!source.CanSeek && size is null)
        {
            throw new ArgumentException("Seekable stream is required if no size is given.");
        }

        // SourceStream.Length only includes loaded parts. A read can discover
        // more unless the caller is reading one volume at a time.
        if (size is long requested && source is SourceStream { IsVolumes: false })
        {
            return requested;
        }

        var realSize = size ?? source.Length;
        // SharpCompressStream can report the length of its rewind buffer.
        if (source.CanSeek && source is not SharpCompressStream)
        {
            var available = Math.Max(0, source.Length - source.Position);
            if (available < realSize)
            {
                throw new ArchiveOperationException(
                    $"The source stream for '{filename}' has only {available} of {realSize} bytes after its current position."
                );
            }
        }
        return realSize;
    }

    private void SetEntryType(TarHeader header, TarHeader? link)
    {
        if (link is null)
        {
            // This is '0', the POSIX type of regular files. EntryType.File is the NUL of V7 archives,
            // which readers such as Python take for a directory if the name field ends with a slash.
            // The shortened name that follows a GNU long name can do that.
            header.EntryType = EntryType.OldFile;
            return;
        }

        header.EntryType = link.EntryType;
        // A hard link target is the name of another entry, so it has to change with that name.
        header.LinkName =
            link.EntryType == EntryType.HardLink
                ? NormalizeFilename(link.LinkName.NotNull("LinkName is null"))
                : link.LinkName;
    }

    // The header already promises realSize bytes. Padding a shorter entry
    // to 512 would put the next header where readers expect data.
    private static void ThrowIfShort(string filename, long written, long expected)
    {
        if (written < expected)
        {
            throw new ArchiveOperationException(
                $"The source stream for '{filename}' ended after {written} of {expected} bytes."
            );
        }
    }

    private void PadTo512(long size)
    {
        var zeros = unchecked((int)(((size + 511L) & ~511L) - size));

        OutputStream.NotNull().Write(TarHeader.ZeroPadding, 0, zeros);
    }

    protected override void Dispose(bool isDisposing)
    {
        if (isDisposing && !_isDisposed)
        {
            if (_finalizeArchiveOnClose)
            {
                OutputStream
                    .NotNull()
                    .Write(TarHeader.ZeroPadding, 0, TarHeader.ZeroPadding.Length);
            }
            // Use IFinishable interface for generic finalization
            if (OutputStream is IFinishable finishable)
            {
                finishable.Finish();
            }
            _isDisposed = true;
        }
        base.Dispose(isDisposing);
    }
}
