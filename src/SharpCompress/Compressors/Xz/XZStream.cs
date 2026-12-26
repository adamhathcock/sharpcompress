#nullable disable

using System;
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

    private bool _endOfStream;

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

    // TODO verify Index
    private void ReadFooter() => Footer = XZFooter.FromStream(BaseStream);

    // TODO verify footer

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
        _currentBlock?.Dispose();
        _currentBlock = new XZBlock(BaseStream, Header.BlockCheckType, Header.BlockCheckSize);
    }
}
