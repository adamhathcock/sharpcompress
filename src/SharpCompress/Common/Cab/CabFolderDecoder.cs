using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Compressors.Lzx;

namespace SharpCompress.Common.Cab;

/// <summary>
/// Reads the CFDATA blocks of one folder as a continuous stream of uncompressed bytes.
/// </summary>
internal sealed partial class CabFolderDecoder : IDisposable
{
    private const int BlockHeaderSize = 8;
    private const int WindowSize = 0x8000;

    private readonly CabInput _input;
    private readonly CabFolder _folder;
    private readonly byte[] _blockHeader;
    private int _blocksRead;
    private byte[] _packed = [];
    private byte[] _block = [];
    private int _blockPosition;
    private int _blockLength;
    private long _position;

    // Each MSZIP block is a DEFLATE stream of its own that can refer to the blocks before it.
    private byte[]? _history;
    private int _historyLength;
    private ZlibCodec? _codec;

    // The blocks of an LZX folder are the frames of one stream. The window can take 2 MB, so it is
    // released with the folder. Entries that the caller keeps still refer to this object.
    private LzxDecoder? _lzx;

    internal CabFolderDecoder(CabInput input, CabFolder folder)
    {
        _input = input;
        _folder = folder;
        _blockHeader = new byte[BlockHeaderSize + folder.BlockReserveSize];
    }

    /// <summary>
    /// A block could not be read, so the data after it is lost as well.
    /// </summary>
    internal bool IsFaulted { get; private set; }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal async ValueTask SkipToAsync(uint position, CancellationToken cancellationToken)
    {
        if (position < _position)
        {
            throw new InvalidFormatException("The data of files in the cabinet overlaps.");
        }
        while (_position < position)
        {
            var available = await FillAsync(cancellationToken).ConfigureAwait(false);
            Advance((int)Math.Min(available, position - _position));
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    internal async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        long remaining,
        Stream? replay,
        CancellationToken cancellationToken
    )
    {
        var available = await FillAsync(cancellationToken).ConfigureAwait(false);
        var count = (int)Math.Min(Math.Min(available, buffer.Length), remaining);
        if (replay is not null)
        {
            IsFaulted = true;
            await replay
                .WriteAsync(_block, _blockPosition, count, cancellationToken)
                .ConfigureAwait(false);
            if (count == remaining)
            {
                // Finish pending file writes while a failure still faults the entry.
                await replay.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            IsFaulted = false;
        }
        _block.AsMemory(_blockPosition, count).CopyTo(buffer);
        Advance(count);
        return count;
    }

    private void Advance(int count)
    {
        _blockPosition += count;
        _position += count;
    }

    /// <summary>
    /// Returns the number of bytes left in the current block, which is never zero.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> FillAsync(CancellationToken cancellationToken)
    {
        if (IsFaulted)
        {
            throw new InvalidFormatException("An earlier read of the cabinet folder failed.");
        }
        if (_blockPosition == _blockLength)
        {
            IsFaulted = true;
            await ReadBlockAsync(cancellationToken).ConfigureAwait(false);
            IsFaulted = false;
        }
        return _blockLength - _blockPosition;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask ReadBlockAsync(CancellationToken cancellationToken)
    {
        if (_blocksRead == _folder.BlockCount)
        {
            throw new IncompleteArchiveException("The cabinet folder is shorter than its files.");
        }
        if (_blocksRead == 0)
        {
            await _input.SkipToAsync(_folder.DataOffset, cancellationToken).ConfigureAwait(false);
        }
        _blocksRead++;

        await _input
            .ReadExactAsync(_blockHeader, _blockHeader.Length, cancellationToken)
            .ConfigureAwait(false);
        var checksum = BinaryPrimitives.ReadUInt32LittleEndian(_blockHeader);
        var packedLength = BinaryPrimitives.ReadUInt16LittleEndian(_blockHeader.AsSpan(4));
        var length = BinaryPrimitives.ReadUInt16LittleEndian(_blockHeader.AsSpan(6));
        if (_packed.Length < packedLength)
        {
            _packed = new byte[packedLength];
        }
        await _input.ReadExactAsync(_packed, packedLength, cancellationToken).ConfigureAwait(false);

        // Zero means that the writer did not calculate a checksum.
        if (
            checksum != 0
            && checksum
                != ComputeChecksum(
                    _blockHeader.AsSpan(4),
                    ComputeChecksum(_packed.AsSpan(0, packedLength), 0)
                )
        )
        {
            throw new InvalidFormatException("The checksum of a cabinet block is wrong.");
        }
        if (length == 0)
        {
            throw new MultiVolumeExtractionException(
                "The block continues in the next cabinet, which is not supported."
            );
        }
        Unpack(packedLength, length);
        _blockPosition = 0;
        _blockLength = length;
    }

    private void Unpack(int packedLength, int length)
    {
        if (_folder.Method == CabCompressionMethod.None)
        {
            if (packedLength != length)
            {
                throw new InvalidFormatException("The size of a cabinet block is wrong.");
            }
            (_block, _packed) = (_packed, _block);
            return;
        }

        if (_folder.Method == CabCompressionMethod.Lzx)
        {
            if (_blocksRead == 1)
            {
                _lzx = new LzxDecoder(_folder.WindowBits);
            }
            else if (_lzx is null)
            {
                throw new ObjectDisposedException(
                    nameof(CabFolderDecoder),
                    "The reader has moved past the folder of this cabinet entry."
                );
            }
            if (_block.Length < length)
            {
                _block = new byte[Math.Max(length, LzxDecoder.FrameSize)];
            }
            _lzx.DecodeFrame(_packed, packedLength, _block.AsSpan(0, length));
            return;
        }

        if (length > WindowSize || packedLength < 2 || !_packed.AsSpan(0, 2).SequenceEqual("CK"u8))
        {
            throw new InvalidFormatException("Invalid MSZIP block in the cabinet.");
        }
        if (_block.Length == 0)
        {
            _block = new byte[WindowSize];
        }
        Inflate(packedLength, length);
    }

    private void Inflate(int packedLength, int length)
    {
        if (_codec is null)
        {
            _codec = new ZlibCodec();
            _codec.InitializeInflate(expectRfc1950Header: false);
        }
        else
        {
            // The inflater copies its dictionary before overwriting the previous output.
            // Only a short, non-final block can need history from multiple blocks.
            _codec.RestartRawInflate(_history ?? _block, _historyLength);
        }
        var kept = Math.Min(_historyLength, WindowSize - length);
        if (kept > 0 && _blocksRead < _folder.BlockCount)
        {
            var previous = _history ?? _block;
            _history ??= new byte[WindowSize];
            Buffer.BlockCopy(previous, _historyLength - kept, _history, 0, kept);
        }
        _codec.InputBuffer = _packed;
        _codec.NextIn = 2;
        _codec.AvailableBytesIn = packedLength - 2;
        _codec.OutputBuffer = _block;
        _codec.NextOut = 0;
        _codec.AvailableBytesOut = length;

        int result;
        try
        {
            result = _codec.Inflate(FlushType.None);
            if (result == ZlibConstants.Z_OK)
            {
                // The output is full, but the end of the stream was not reached yet.
                result = _codec.Inflate(FlushType.None);
            }
        }
        catch (ZlibException e)
        {
            throw new InvalidFormatException("Invalid MSZIP block in the cabinet.", e);
        }
        if (result != ZlibConstants.Z_STREAM_END || _codec.AvailableBytesOut != 0)
        {
            throw new InvalidFormatException("Invalid MSZIP block in the cabinet.");
        }
        if (_history is not null && _blocksRead < _folder.BlockCount)
        {
            Buffer.BlockCopy(_block, 0, _history, kept, length);
        }
        _historyLength = kept + length;
    }

    /// <summary>
    /// XORs the data as little-endian integers. The one to three bytes at the end are big-endian.
    /// </summary>
    private static uint ComputeChecksum(ReadOnlySpan<byte> data, uint checksum)
    {
        while (data.Length >= 4)
        {
            checksum ^= BinaryPrimitives.ReadUInt32LittleEndian(data);
            data = data.Slice(4);
        }
        uint rest = 0;
        foreach (var value in data)
        {
            rest = (rest << 8) | value;
        }
        return checksum ^ rest;
    }

    public void Dispose()
    {
        _codec?.EndInflate();
        _codec = null;
        _lzx = null;
    }
}
