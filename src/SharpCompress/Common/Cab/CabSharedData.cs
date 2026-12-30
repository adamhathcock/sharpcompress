using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Cab;

/// <summary>
/// Data that several files refer to. Installers store identical files only once.
/// </summary>
/// <remarks>
/// The reader owns one replay stream for the current group of identical files.
/// </remarks>
internal sealed partial class CabSharedData : IDisposable
{
    internal const int MemoryLimit = 1024 * 1024;
    private Stream? _data;
    private CabFolderDecoder? _owner;
    internal bool HasData => _data is not null;

    private static Stream CreateStorage(uint size) =>
        size <= MemoryLimit
            ? new MemoryStream((int)size)
            : new FileStream(
                Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                Constants.BufferSize,
                FileOptions.DeleteOnClose | FileOptions.Asynchronous
            );

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal async ValueTask<Stream> OpenAsync(
        CabFolderDecoder decoder,
        CabFileHeader header,
        CancellationToken cancellationToken
    )
    {
        if (_data is null)
        {
            await decoder.SkipToAsync(header.Offset, cancellationToken).ConfigureAwait(false);
            return BeginCopy(decoder, header.Size, CreateStorage(header.Size));
        }
        if (_data.Length != header.Size)
        {
            throw new IncompleteArchiveException("The shared cabinet file was not fully read.");
        }
        _data.Position = 0;
        return SharpCompressStream.CreateNonDisposing(_data);
    }

    // EntryStream drains healthy partial reads on disposal, completing the cache
    // before another entry in this group can replay it.
    internal CabEntryStream BeginCopy(CabFolderDecoder decoder, uint size, Stream storage)
    {
        _data = storage;
        _owner = decoder;
        return new CabEntryStream(decoder, size, storage);
    }

    public void Dispose()
    {
        try
        {
            var data = _data;
            _data = null;
            data?.Dispose();
        }
        catch when (_owner is { IsFaulted: true })
        {
            // A failed flush must not replace the original read or cache write error.
        }
    }
}
