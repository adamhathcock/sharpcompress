using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common.Cab;

/// <summary>
/// Reads the cabinet forward and tracks the position, because the stream may not be seekable.
/// </summary>
internal sealed partial class CabInput
{
    private readonly Stream _stream;
    private long _position;

    // A failed or cancelled read may have consumed bytes, so the position is unknown afterwards.
    private bool _failed;

    internal CabInput(Stream stream) => _stream = stream;

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal async ValueTask ReadExactAsync(
        byte[] buffer,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowIfFailed();
        _failed = true;
        await _stream.ReadExactAsync(buffer, 0, count, cancellationToken).ConfigureAwait(false);
        _failed = false;
        _position += count;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal async ValueTask SkipToAsync(uint position, CancellationToken cancellationToken)
    {
        ThrowIfFailed();
        if (position < _position)
        {
            throw new InvalidFormatException("The parts of the cabinet are not in order.");
        }
        _failed = true;
#if SYNC_ONLY
        _stream.Skip(position - _position);
#else
        await _stream.SkipAsync(position - _position, cancellationToken).ConfigureAwait(false);
#endif
        _failed = false;
        _position = position;
    }

    private void ThrowIfFailed()
    {
        if (_failed)
        {
            throw new ArchiveOperationException(
                "The cabinet can't be read further after an earlier error."
            );
        }
    }
}
