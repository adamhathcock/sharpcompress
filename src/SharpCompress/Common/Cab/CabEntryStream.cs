using System;
using System.IO;
using System.Runtime.CompilerServices;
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
    private readonly Stream? _replay;
    private long _remaining;

    internal CabEntryStream(CabFolderDecoder decoder, uint size, Stream? replay = null)
    {
        _decoder = decoder;
        _replay = replay;
        Length = size;
        _remaining = size;
    }

    bool IFaultableStream.IsFaulted => _decoder.IsFaulted;

    private byte[]? _singleByte;

    public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position
    {
        get => Length - _remaining;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ThrowHelper.ValidateReadArguments(buffer, offset, count);
        return ReadCore(buffer.AsSpan(offset, count));
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowHelper.ValidateReadArguments(buffer, offset, count);
        return ReadCoreAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

#if !LEGACY_DOTNET
    public override int Read(Span<byte> buffer) => ReadCore(buffer);

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    ) => ReadCoreAsync(buffer, cancellationToken);
#endif

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadCoreAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty || _remaining == 0)
        {
            return 0;
        }
        var read = await _decoder
            .ReadAsync(buffer, _remaining, _replay, cancellationToken)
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
