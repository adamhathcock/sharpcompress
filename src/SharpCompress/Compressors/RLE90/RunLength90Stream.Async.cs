using System;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Compressors.RLE90;

public partial class RunLength90Stream
{
    private byte[]? _singleByte;

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        // Preserve the async overload's faulted-task behavior for invalid arguments.
        if (buffer is null)
        {
            return Task.FromException<int>(new ArgumentNullException(nameof(buffer)));
        }
        if (offset < 0 || count < 0 || offset > buffer.Length - count)
        {
            return Task.FromException<int>(new ArgumentOutOfRangeException(nameof(offset)));
        }

        return ReadCoreAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

#if !LEGACY_DOTNET
    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        if (buffer.IsEmpty)
        {
            return ValueTask.FromResult(0);
        }

        // Derived streams may override only the array overload.
        return GetType() == typeof(RunLength90Stream)
            ? ReadCoreAsync(buffer, cancellationToken)
            : base.ReadAsync(buffer, cancellationToken);
    }
#endif

    private async ValueTask<int> ReadCoreAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken
    )
    {
        int bytesWritten = 0;
        var destination = buffer.Span;

        while (bytesWritten < buffer.Length && !_endOfCompressedData)
        {
            // Handle pending repeat bytes first
            if (_repeatCount > 0)
            {
                int toWrite = Math.Min(_repeatCount, buffer.Length - bytesWritten);
                destination.Slice(bytesWritten, toWrite).Fill(_lastByte);
                bytesWritten += toWrite;
                _repeatCount -= toWrite;
                continue;
            }

            // Try to read the next byte from compressed data
            if (_bytesReadFromSource >= _compressedSize)
            {
                _endOfCompressedData = true;
                break;
            }

            var singleByte = _singleByte ??= new byte[1];
            // Avoid calling MemoryManager.GetSpan for every literal. A suspension
            // ends the span's lifetime, so reacquire it before writing again.
            var pending = _stream.ReadAsync(singleByte, 0, 1, cancellationToken);
            int bytesRead;
            if (pending.IsCompleted)
            {
                bytesRead = pending.GetAwaiter().GetResult();
            }
            else
            {
                bytesRead = await pending.ConfigureAwait(false);
                destination = buffer.Span;
            }
            if (bytesRead == 0)
            {
                _endOfCompressedData = true;
                break;
            }

            _bytesReadFromSource++;
            byte c = singleByte[0];

            if (_inDleMode)
            {
                _inDleMode = false;

                if (c == 0)
                {
                    destination[bytesWritten++] = DLE;
                    _lastByte = DLE;
                }
                else
                {
                    _repeatCount = c - 1;
                    // We'll handle these repeats in next loop iteration.
                }
            }
            else if (c == DLE)
            {
                _inDleMode = true;
            }
            else
            {
                destination[bytesWritten++] = c;
                _lastByte = c;
            }
        }

        return bytesWritten;
    }
}
