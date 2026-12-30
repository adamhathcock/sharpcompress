#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Xz;

[CLSCompliant(false)]
public sealed partial class XZStream : XZReadOnlyStream
{
    private readonly bool _decompressConcatenated;

    /// <summary>
    /// Creates a stream that decompresses all concatenated XZ streams of <paramref name="baseStream"/>.
    /// </summary>
    public XZStream(Stream baseStream)
        : this(baseStream, true) { }

    internal XZStream(Stream baseStream, bool decompressConcatenated)
        : base(baseStream) => _decompressConcatenated = decompressConcatenated;

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isDisposed)
        {
            _isDisposed = true;
            _currentBlock?.Dispose();
        }
        base.Dispose(disposing);
    }

    private bool _isDisposed;

    public override bool CanRead => !_isDisposed && base.CanRead;

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(XZStream));
        }
    }

    public static bool IsXZStream(Stream stream)
    {
        try
        {
            return null != XZHeader.FromStream(stream);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void AssertBlockCheckTypeIsSupported()
    {
        switch (Header.BlockCheckType)
        {
            case CheckType.NONE:
            case CheckType.CRC32:
            case CheckType.CRC64:
            case CheckType.SHA256:
                break;
            default:
                throw new InvalidFormatException("Check Type unknown to this version of decoder.");
        }
    }

    public XZHeader Header { get; private set; }
    public XZIndex Index { get; private set; }
    public XZFooter Footer { get; private set; }
    public bool HeaderIsRead { get; private set; }
    private XZBlock _currentBlock;

    // Unpadded and uncompressed size of every block of the current stream decoded so far,
    // checked against its Index.
    private readonly List<(ulong UnpaddedSize, ulong UncompressedSize)> _blockSizes = new();

    private bool _endOfStream;
    private byte[] _singleByte;

    public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

    public override int Read(byte[] buffer, int offset, int count)
    {
        ThrowIfDisposed();
        var bytesRead = 0;
        if (_endOfStream)
        {
            return bytesRead;
        }

        if (!HeaderIsRead)
        {
            ReadHeader();
        }

        while (true)
        {
            bytesRead += ReadBlocks(buffer, offset + bytesRead, count - bytesRead);
            if (bytesRead == count)
            {
                return bytesRead;
            }

            ReadIndex();
            ReadFooter();
            ValidateIndexAndFooter();
            if (!StartNextStream(ReadNextHeader()))
            {
                return bytesRead;
            }
        }
    }

    private void ReadHeader()
    {
        Header = XZHeader.FromStream(BaseStream);
        AssertBlockCheckTypeIsSupported();
        HeaderIsRead = true;
    }

    private XZHeader ReadNextHeader() =>
        _decompressConcatenated ? XZHeader.FromConcatenatedStream(BaseStream) : null;

    private bool StartNextStream(XZHeader header)
    {
        if (header is null)
        {
            _endOfStream = true;
            return false;
        }
        Header = header;
        AssertBlockCheckTypeIsSupported();
        _currentBlock?.Dispose();
        _currentBlock = null;
        return true;
    }

    private void ReadIndex() => Index = XZIndex.FromStream(BaseStream, true);

    private void ReadFooter() => Footer = XZFooter.FromStream(BaseStream);

    // Checks the Index and Stream Footer of the current stream against its header and blocks.
    private void ValidateIndexAndFooter()
    {
        if (Footer.BackwardSize != Index.IndexSize)
        {
            throw new InvalidFormatException("Backward Size does not match the Index size");
        }

        // The Stream Header flags were validated as { 0x00, check type }; the footer must match.
        var footerFlags = Footer.StreamFlags;
        if (
            footerFlags is null
            || footerFlags.Length != 2
            || footerFlags[0] != 0
            || footerFlags[1] != (byte)Header.BlockCheckType
        )
        {
            throw new InvalidFormatException("Stream Header and Stream Footer flags differ");
        }

        if (Index.NumberOfRecords != (ulong)_blockSizes.Count)
        {
            throw new InvalidFormatException("Index record count does not match the Blocks");
        }

        for (var i = 0; i < _blockSizes.Count; i++)
        {
            var record = Index.Records[i];
            if (
                record.UnpaddedSize != _blockSizes[i].UnpaddedSize
                || record.UncompressedSize != _blockSizes[i].UncompressedSize
            )
            {
                throw new InvalidFormatException("Index record does not match the Block");
            }
        }

        // A concatenated stream that follows has its own blocks and Index.
        _blockSizes.Clear();
    }

    private int ReadBlocks(byte[] buffer, int offset, int count)
    {
        var bytesRead = 0;
        if (_currentBlock is null)
        {
            NextBlock();
        }

        for (; ; )
        {
            try
            {
                if (bytesRead >= count)
                {
                    break;
                }

                var remaining = count - bytesRead;
                var newOffset = offset + bytesRead;
                var justRead = _currentBlock.Read(buffer, newOffset, remaining);
                if (justRead < remaining)
                {
                    NextBlock();
                }

                bytesRead += justRead;
            }
            catch (XZIndexMarkerReachedException)
            {
                break;
            }
        }
        return bytesRead;
    }

    private void NextBlock()
    {
        if (_currentBlock is { IsComplete: true })
        {
            _blockSizes.Add((_currentBlock.UnpaddedBlockSize, _currentBlock.DecompressedBytes));
        }
        _currentBlock?.Dispose();
        _currentBlock = new XZBlock(BaseStream, Header.BlockCheckType, Header.BlockCheckSize);
    }
}
