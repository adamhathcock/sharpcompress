#nullable disable

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.LZMA.RangeCoder;
using SharpCompress.Compressors.PPMd.H;
using SharpCompress.Compressors.PPMd.I1;
using SharpCompress.IO;

namespace SharpCompress.Compressors.PPMd;

public class PpmdStream : Stream, IAsyncDisposable
{
    private readonly PpmdProperties _properties;
    private readonly Stream _stream;
    private readonly bool _compress;
    private Model _model;
    private ModelPpm _modelH;
    private Decoder _decoder;
    private long _position;
    private byte[] _singleByte;
    private bool _isDisposed;
    private int _decodeEnd;

    private PpmdStream(PpmdProperties properties, Stream stream, bool compress)
    {
        _properties = properties;
        _stream = stream;
        _compress = compress;

        try
        {
            InitializeSync(stream, compress);
        }
        catch
        {
            // Construction has not transferred ownership to a caller yet.
            _modelH?.Dispose();
            throw;
        }
    }

    private PpmdStream(
        PpmdProperties properties,
        Stream stream,
        bool compress,
        bool skipInitialization
    )
    {
        _properties = properties;
        _stream = stream;
        _compress = compress;

        // Skip initialization - used by CreateAsync
    }

    private void InitializeSync(Stream stream, bool compress)
    {
        if (
            compress
            && (_properties.Version == PpmdVersion.H || _properties.Version == PpmdVersion.H7Z)
        )
        {
            throw new NotImplementedException("PPMd H/H7Z compression not supported");
        }
        if (_properties.Version == PpmdVersion.I1)
        {
            _model = new Model();
            if (compress)
            {
                _model.EncodeStart(_properties);
            }
            else
            {
                _model.DecodeStart(stream, _properties);
            }
        }
        if (_properties.Version == PpmdVersion.H)
        {
            _modelH = new ModelPpm();
            _modelH.DecodeInit(stream, _properties.ModelOrder, _properties.AllocatorSize);
        }
        if (_properties.Version == PpmdVersion.H7Z)
        {
            _modelH = new ModelPpm();
            _modelH.DecodeInit(null, _properties.ModelOrder, _properties.AllocatorSize);
            _decoder = new Decoder();
            _decoder.Init(stream);
        }
    }

    public static PpmdStream Create(PpmdProperties properties, Stream stream, bool compress) =>
        new PpmdStream(properties, stream, compress);

    public static async ValueTask<PpmdStream> CreateAsync(
        PpmdProperties properties,
        Stream stream,
        bool compress,
        CancellationToken cancellationToken = default
    )
    {
        ThrowHelper.ThrowIfNull(stream);

        if (properties.Version == PpmdVersion.H && compress)
        {
            throw new NotImplementedException("PPMd H version compression not supported");
        }

        if (properties.Version == PpmdVersion.H7Z && compress)
        {
            throw new NotImplementedException("PPMd H7Z version compression not supported");
        }

        var instance = new PpmdStream(properties, stream, compress, skipInitialization: true);

        try
        {
            if (properties.Version == PpmdVersion.I1)
            {
                instance._model = new Model();
                if (compress)
                {
                    instance._model.EncodeStart(properties);
                }
                else
                {
                    await instance
                        ._model.DecodeStartAsync(stream, properties, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            else if (properties.Version == PpmdVersion.H)
            {
                instance._modelH = new ModelPpm();
                await instance
                    ._modelH.DecodeInitAsync(
                        stream,
                        properties.ModelOrder,
                        properties.AllocatorSize,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            else if (properties.Version == PpmdVersion.H7Z)
            {
                instance._modelH = new ModelPpm();
                await instance
                    ._modelH.DecodeInitAsync(
                        null,
                        properties.ModelOrder,
                        properties.AllocatorSize,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                instance._decoder = new Decoder();
                await instance._decoder.InitAsync(stream, cancellationToken).ConfigureAwait(false);
            }

            return instance;
        }
        catch
        {
            // An encoder that failed to start must not flush a partial stream.
            instance._modelH?.Dispose();
            throw;
        }
    }

    public override bool CanRead => !_compress;

    public override bool CanSeek => false;

    public override bool CanWrite => _compress;

    public override void Flush() { }

    protected override void Dispose(bool disposing)
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        if (disposing)
        {
            if (_compress)
            {
                _model.EncodeBlock(_stream, Stream.Null, true);
            }
            ReleaseModel();
            _modelH?.Dispose();
            _modelH = null;
        }
        base.Dispose(disposing);
    }

#if STREAM_DISPOSEASYNC
    public override async ValueTask DisposeAsync()
#else
    public async ValueTask DisposeAsync()
#endif
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        if (_compress)
        {
            using var input = new PooledMemoryStream();
            await _model.EncodeBlockAsync(_stream, input, true).ConfigureAwait(false);
        }
        ReleaseModel();
        _modelH?.Dispose();
        _modelH = null;

#if STREAM_DISPOSEASYNC
        await base.DisposeAsync().ConfigureAwait(false);
#endif
    }

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    private void ReleaseModel()
    {
        var model = Interlocked.Exchange(ref _model, null);
        if (
            !_compress
            && _properties.DecoderCache is { } cache
            && model?.CompletedArena is { } arena
        )
        {
            cache.Return(arena);
        }
    }

    private Model ActiveModel => _model ?? throw new ObjectDisposedException(nameof(PpmdStream));

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(PpmdStream));
        }
    }

    public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

    public override int Read(byte[] buffer, int offset, int count)
    {
        ThrowIfDisposed();
        if (_compress)
        {
            return 0;
        }
        var size = 0;
        if (_properties.Version == PpmdVersion.I1)
        {
            size = ActiveModel.DecodeBlock(_stream, buffer, offset, count);
        }
        if (_properties.Version == PpmdVersion.H)
        {
            int c;
            while (size < count && (c = _modelH.DecodeChar()) >= 0)
            {
                buffer[offset++] = (byte)c;
                size++;
            }
        }
        if (_properties.Version == PpmdVersion.H7Z)
        {
            while (size < count && CanDecode())
            {
                var c = _modelH.DecodeChar(_decoder);
                if (c < 0)
                {
                    _decodeEnd = c;
                    continue;
                }
                buffer[offset++] = (byte)c;
                size++;
            }
        }
        _position += size;
        return size;
    }

    // DecodeChar returns -1 for the end mark and -2 for a data error. The model is not consistent
    // after either, so never decode again: return the end, or repeat the error.
    private bool CanDecode() =>
        _decodeEnd switch
        {
            0 => true,
            // As in 7-Zip, an end mark is valid only when the range code is zero.
            -1 when _decoder.IsFinished => false,
            _ => throw new LZMA.DataErrorException(),
        };

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowIfDisposed();
        if (_compress)
        {
            return 0;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var size = 0;
        if (_properties.Version == PpmdVersion.I1)
        {
            size = await ActiveModel
                .DecodeBlockAsync(_stream, buffer.AsMemory(offset, count), cancellationToken)
                .ConfigureAwait(false);
        }
        if (_properties.Version == PpmdVersion.H)
        {
            int c;
            while (
                size < count
                && (c = await _modelH.DecodeCharAsync(cancellationToken).ConfigureAwait(false)) >= 0
            )
            {
                buffer[offset++] = (byte)c;
                size++;
            }
        }
        if (_properties.Version == PpmdVersion.H7Z)
        {
            while (size < count && CanDecode())
            {
                var c = await _modelH
                    .DecodeCharAsync(_decoder, cancellationToken)
                    .ConfigureAwait(false);
                if (c < 0)
                {
                    _decodeEnd = c;
                    continue;
                }
                buffer[offset++] = (byte)c;
                size++;
            }
        }
        _position += size;
        return size;
    }

#if !LEGACY_DOTNET
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();
        if (_compress)
        {
            return 0;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var size = 0;
        var offset = 0;
        var count = buffer.Length;

        if (_properties.Version == PpmdVersion.I1)
        {
            size = await ActiveModel
                .DecodeBlockAsync(_stream, buffer, cancellationToken)
                .ConfigureAwait(false);
        }
        if (_properties.Version == PpmdVersion.H)
        {
            int c;
            while (
                size < count
                && (c = await _modelH.DecodeCharAsync(cancellationToken).ConfigureAwait(false)) >= 0
            )
            {
                buffer.Span[offset++] = (byte)c;
                size++;
            }
        }
        if (_properties.Version == PpmdVersion.H7Z)
        {
            while (size < count && CanDecode())
            {
                var c = await _modelH
                    .DecodeCharAsync(_decoder, cancellationToken)
                    .ConfigureAwait(false);
                if (c < 0)
                {
                    _decodeEnd = c;
                    continue;
                }
                buffer.Span[offset++] = (byte)c;
                size++;
            }
        }
        _position += size;
        return size;
    }
#endif

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (_compress)
        {
            ActiveModel.EncodeBlock(_stream, new MemoryStream(buffer, offset, count), false);
        }
    }

    public override async Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_compress)
        {
            await ActiveModel
                .EncodeBlockAsync(
                    _stream,
                    new MemoryStream(buffer, offset, count),
                    false,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

#if !LEGACY_DOTNET
    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_compress)
        {
            using var input = new ReadOnlyMemoryStream(buffer);
            await ActiveModel
                .EncodeBlockAsync(_stream, input, false, cancellationToken)
                .ConfigureAwait(false);
        }
    }
#endif
}
