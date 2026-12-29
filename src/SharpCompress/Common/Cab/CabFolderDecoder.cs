using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.Deflate;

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
    private readonly byte[] _history = new byte[WindowSize];
    private int _historyLength;
    private ZlibCodec? _codec;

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
    internal async ValueTask<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        var available = await FillAsync(cancellationToken).ConfigureAwait(false);
        count = Math.Min(available, count);
        Buffer.BlockCopy(_block, _blockPosition, buffer, offset, count);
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
    private async ValueTask<int> FillAsync(CancellationToken cancellationToken)
    {
        if (_blockPosition == _blockLength)
        {
            if (IsFaulted)
            {
                throw new InvalidFormatException("An earlier block of the folder is damaged.");
            }
            IsFaulted = true;
            await ReadBlockAsync(cancellationToken).ConfigureAwait(false);
            IsFaulted = false;
        }
        return _blockLength - _blockPosition;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask ReadBlockAsync(CancellationToken cancellationToken)
    {
        if (_blocksRead == _folder.BlockCount)
        {
            throw new InvalidFormatException("The cabinet folder is shorter than its files.");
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

        if (length > WindowSize || packedLength < 2 || !_packed.AsSpan(0, 2).SequenceEqual("CK"u8))
        {
            throw new InvalidFormatException("Invalid MSZIP block in the cabinet.");
        }
        if (_block.Length == 0)
        {
            _block = new byte[WindowSize];
        }
        Inflate(packedLength, length);
        AddHistory(length);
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
            _codec.RestartRawInflate(_history, _historyLength);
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
    }

    private void AddHistory(int length)
    {
        // Only the last block is shorter than the window in practice.
        var kept = Math.Min(_historyLength, WindowSize - length);
        Buffer.BlockCopy(_history, _historyLength - kept, _history, 0, kept);
        Buffer.BlockCopy(_block, 0, _history, kept, length);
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
    }
}
