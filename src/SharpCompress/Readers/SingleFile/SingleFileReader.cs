using System.Collections.Generic;
using System.IO;
using SharpCompress.Common;
using SharpCompress.Common.SingleFile;
using SharpCompress.Factories;

namespace SharpCompress.Readers.SingleFile;

/// <summary>
/// Reads the only entry of a file that is compressed without an archive format around it.
/// </summary>
internal sealed class SingleFileReader(
    Stream stream,
    ReaderOptions options,
    SingleFileFactory format
) : AbstractReader<SingleFileEntry, SingleFileVolume>(options, format.ArchiveType)
{
    public override SingleFileVolume Volume { get; } = new(stream, options);

    protected override IEnumerable<SingleFileEntry> GetEntries(Stream stream)
    {
        var name = CompressedFileName.Derive(stream, format.Extensions);
        yield return new SingleFileEntry(
            new SingleFilePart(stream, name, format.CompressionType, Options),
            Options
        );
    }

    protected override IAsyncEnumerable<SingleFileEntry> GetEntriesAsync(Stream stream) =>
        GetEntries(stream).ToAsyncEnumerable();
}
