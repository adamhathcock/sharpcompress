using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Cab;

/// <summary>
/// The part of a folder that belongs to one file.
/// </summary>
internal sealed partial class CabEntryStream : AsyncDisposableStream, IFaultableStream
{
    private readonly CabFolderDecoder _decoder;
    private long _remaining;

    internal CabEntryStream(CabFolderDecoder decoder, uint size)
    {
        _decoder = decoder;
        Length = size;
        _remaining = size;
    }

    bool IFaultableStream.IsFaulted => _decoder.IsFaulted;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position
    {
        get => Length - _remaining;
        set => throw new NotSupportedException();
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowHelper.ValidateReadArguments(buffer, offset, count);
        count = (int)Math.Min(count, _remaining);
        if (count == 0)
        {
            return 0;
        }
        var read = await _decoder
            .ReadAsync(buffer, offset, count, cancellationToken)
            .ConfigureAwait(false);
        _remaining -= read;
        return read;
    }

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();
}
