// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Buffers;
using System.Threading;

namespace SharpCompress.Compressors.Deflate64;

/// <summary>
/// This class maintains a window for decompressed output.
/// We need to keep this because the decompressed information can be
/// a literal or a length/distance pair. For length/distance pair,
/// we need to look back in the output window and copy bytes from there.
/// We use a byte array of WindowSize circularly.
/// </summary>
internal sealed class OutputWindow : IDisposable
{
    // With Deflate64 we can have up to a 65536 length as well as up to a 65538 distance. This means we need a Window that is at
    // least 131074 bytes long so we have space to retrieve up to a full 64kb in lookback and place it in our buffer without
    // overwriting existing data. OutputWindow requires that the WindowSize be an exponent of 2, so we round up to 2^18.
    private const int WINDOW_SIZE = 262144;
    private const int WINDOW_MASK = 262143;

    private byte[] _window;
    private int _end; // this is the position to where we should write next byte
    private int _bytesUsed; // The number of bytes in the output window which is not consumed.

    public OutputWindow()
    {
        _window = ArrayPool<byte>.Shared.Rent(WINDOW_SIZE);
        // Preserve the zero-initialized history of the old array.
        _window.AsSpan(0, WINDOW_SIZE).Clear();
    }

    public void Dispose()
    {
        var window = Interlocked.Exchange(ref _window, Array.Empty<byte>());
        if (window.Length != 0)
        {
            ArrayPool<byte>.Shared.Return(window, clearArray: true);
        }
    }

    /// <summary>Add a byte to output window.</summary>
    public void Write(byte b)
    {
        _window[_end++] = b;
        _end &= WINDOW_MASK;
        ++_bytesUsed;
    }

    public void WriteLengthDistance(int length, int distance)
    {
        // move backwards distance bytes in the output stream,
        // and copy length bytes from this position to the output stream.
        _bytesUsed += length;
        var copyStart = (_end - distance) & WINDOW_MASK; // start position for coping.

        var border = WINDOW_SIZE - length;
        if (copyStart <= border && _end < border)
        {
            if (length <= distance)
            {
                Array.Copy(_window, copyStart, _window, _end, length);
                _end += length;
            }
            else
            {
                // The referenced string may overlap the current
                // position; for example, if the last 2 bytes decoded have values
                // X and Y, a string reference with <length = 5, distance = 2>
                // adds X,Y,X,Y,X to the output stream.
                while (length-- > 0)
                {
                    _window[_end++] = _window[copyStart++];
                }
            }
        }
        else
        {
            // copy byte by byte
            while (length-- > 0)
            {
                _window[_end++] = _window[copyStart++];
                _end &= WINDOW_MASK;
                copyStart &= WINDOW_MASK;
            }
        }
    }

    /// <summary>
    /// Copy up to length of bytes from input directly.
    /// This is used for uncompressed block.
    /// </summary>
    public int CopyFrom(InputBuffer input, int length)
    {
        length = Math.Min(Math.Min(length, WINDOW_SIZE - _bytesUsed), input.AvailableBytes);
        int copied;

        // We might need wrap around to copy all bytes.
        var tailLen = WINDOW_SIZE - _end;
        if (length > tailLen)
        {
            // copy the first part
            copied = input.CopyTo(_window, _end, tailLen);
            if (copied == tailLen)
            {
                // only try to copy the second part if we have enough bytes in input
                copied += input.CopyTo(_window, 0, length - tailLen);
            }
        }
        else
        {
            // only one copy is needed if there is no wrap around.
            copied = input.CopyTo(_window, _end, length);
        }

        _end = (_end + copied) & WINDOW_MASK;
        _bytesUsed += copied;
        return copied;
    }

    /// <summary>Free space in output window.</summary>
    public int FreeBytes => WINDOW_SIZE - _bytesUsed;

    /// <summary>Bytes not consumed in output window.</summary>
    public int AvailableBytes => _bytesUsed;

    /// <summary>Copy the decompressed bytes to output array.</summary>
    public int CopyTo(byte[] output, int offset, int length)
    {
        int copyEnd;

        if (length > _bytesUsed)
        {
            // we can copy all the decompressed bytes out
            copyEnd = _end;
            length = _bytesUsed;
        }
        else
        {
            copyEnd = (_end - _bytesUsed + length) & WINDOW_MASK; // copy length of bytes
        }

        var copied = length;

        var tailLen = length - copyEnd;
        if (tailLen > 0)
        {
            // this means we need to copy two parts separately
            // copy tailLen bytes from the end of output window
            Array.Copy(_window, WINDOW_SIZE - tailLen, output, offset, tailLen);
            offset += tailLen;
            length = copyEnd;
        }
        Array.Copy(_window, copyEnd - length, output, offset, length);
        _bytesUsed -= copied;
        return copied;
    }
}
