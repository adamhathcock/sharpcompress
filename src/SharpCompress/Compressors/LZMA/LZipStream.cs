using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Crypto;
using SharpCompress.IO;
using SharpCompress.Providers;

namespace SharpCompress.Compressors.LZMA;

// TODO:
// - Write as well as read
// - Multi-volume support
// - Use of the data size / member size values at the end of the stream

/// <summary>
/// Stream supporting the LZIP format, as documented at http://www.nongnu.org/lzip/manual/lzip_manual.html
/// All members of a multimember file are decompressed, as if they were one.
/// </summary>
public sealed partial class LZipStream : Stream, IFinishable
{
    private const int HeaderSize = 6;
    private const int TrailerSize = 20;
    private const int DefaultDictionarySize = 104 * 1024;
    private const int MinDictionarySize = 1 << 12;
    private const int MaxDictionarySize = 1 << 29;

    private Stream _stream;
    private readonly CountingStream? _countingWritableSubStream;
    private readonly CountingStream? _countingReadableSubStream;
    private readonly uint[]? _crc32Table;
    private readonly ulong? _expectedDataSize;
    private readonly ulong? _expectedMemberSize;
    private readonly bool _skipTrailerValidation;
    private bool _disposed;
    private bool _finished;
    private bool _lastMemberEnded;
    private byte[]? _singleByte;
    private uint _seed = Crc32Stream.DEFAULT_SEED;
    private ulong _readCount;
    private long _compressedDataStartPosition;

    private long _writeCount;
    private readonly Stream? _originalStream;
    private readonly bool _leaveOpen;

    private LZipStream(
        Stream stream,
        CompressionMode mode,
        bool leaveOpen = false,
        int dictionarySize = DefaultDictionarySize
    )
    {
        Mode = mode;
        _originalStream = stream;
        _leaveOpen = leaveOpen;

        if (mode == CompressionMode.Decompress)
        {
            _skipTrailerValidation = stream is SharpCompressStream;
            var dSize = ValidateAndReadSize(stream);
            if (dSize == 0)
            {
                throw new InvalidFormatException("Not an LZip stream");
            }
            var properties = GetProperties(dSize);
            var trailerStream = GetSeekableTrailerStream(stream);
            if (trailerStream is not null && trailerStream.Length >= HeaderSize + TrailerSize)
            {
                var position = trailerStream.Position;
                trailerStream.Position = trailerStream.Length - 16;
                Span<byte> sizeTrailer = stackalloc byte[16];
                trailerStream.ReadFully(sizeTrailer);
                var dataSize = BinaryPrimitives.ReadUInt64LittleEndian(sizeTrailer);
                var memberSize = BinaryPrimitives.ReadUInt64LittleEndian(sizeTrailer[8..]);
                // The sizes at the end of the input are those of the last member. They only
                // apply to this one if it is the last as well, so if it fills the input.
                if (memberSize == (ulong)(trailerStream.Length - position + HeaderSize))
                {
                    if (dataSize > long.MaxValue)
                    {
                        throw new InvalidFormatException("LZip data size is too large.");
                    }
                    _expectedDataSize = dataSize;
                    _expectedMemberSize = memberSize;
                }
                trailerStream.Position = position;
            }
            _compressedDataStartPosition = stream.CanSeek ? stream.Position : 0;
            _countingReadableSubStream = new CountingStream(
                SharpCompressStream.CreateNonDisposing(stream)
            );
            _crc32Table = Crc32Stream.InitializeTable(Crc32Stream.DEFAULT_POLYNOMIAL);
            _stream = LzmaStream.Create(
                properties,
                _countingReadableSubStream,
                inputSize: -1,
                outputSize: _expectedDataSize.HasValue
                    ? checked((long)_expectedDataSize.Value)
                    : -1,
                leaveOpen: true
            );
        }
        else
        {
            _countingWritableSubStream = new CountingStream(
                SharpCompressStream.CreateNonDisposing(stream)
            );
            _stream = new Crc32Stream(
                LzmaStream.Create(
                    new LzmaEncoderProperties(true, dictionarySize),
                    false,
                    null,
                    _countingWritableSubStream
                )
            );
        }
    }

    public void Finish()
    {
        if (!_finished)
        {
            if (Mode == CompressionMode.Compress)
            {
                var crc32Stream = (Crc32Stream)_stream;
                crc32Stream.WrappedStream.Dispose();
                crc32Stream.Dispose();
                var compressedCount = _countingWritableSubStream.NotNull().BytesWritten;

                Span<byte> intBuf = stackalloc byte[8];
                BinaryPrimitives.WriteUInt32LittleEndian(intBuf, crc32Stream.Crc);
                _countingWritableSubStream?.Write(intBuf.Slice(0, 4));

                BinaryPrimitives.WriteInt64LittleEndian(intBuf, _writeCount);
                _countingWritableSubStream?.Write(intBuf);

                //total with headers
                BinaryPrimitives.WriteUInt64LittleEndian(
                    intBuf,
                    (ulong)compressedCount + (ulong)(6 + 20)
                );
                _countingWritableSubStream?.Write(intBuf);
            }
            _finished = true;
        }
    }

    #region Stream methods

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            base.Dispose(disposing);
            return;
        }
        _disposed = true;
        if (disposing)
        {
            Finish();
            _stream.Dispose();
            if (!_leaveOpen)
            {
                _originalStream?.Dispose();
            }
        }
        base.Dispose(disposing);
    }

    public CompressionMode Mode { get; }

    public override bool CanRead => Mode == CompressionMode.Decompress;

    public override bool CanSeek => false;

    public override bool CanWrite => Mode == CompressionMode.Compress;

    public override void Flush() => _stream.Flush();

    // TODO: Both Length and Position are sometimes feasible, but would require
    // reading the output length when we initialize.
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read;
        do
        {
            read = _stream.Read(buffer, offset, count);
            UpdateChecksum(buffer.AsSpan(offset, read));
        } while (read == 0 && count != 0 && StartNextMember());
        return read;
    }

    // LzmaStream.ReadByte does not detect the end of a member of unknown size.
    public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

#if !LEGACY_DOTNET

    public override int Read(Span<byte> buffer)
    {
        int read;
        do
        {
            read = _stream.Read(buffer);
            UpdateChecksum(buffer[..read]);
        } while (read == 0 && !buffer.IsEmpty && StartNextMember());
        return read;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _stream.Write(buffer);

        _writeCount += buffer.Length;
    }
#endif

    public override void Write(byte[] buffer, int offset, int count)
    {
        _stream.Write(buffer, offset, count);
        _writeCount += count;
    }

    public override void WriteByte(byte value)
    {
        _stream.WriteByte(value);
        ++_writeCount;
    }

    // Async methods moved to LZipStream.Async.cs

    #endregion

    /// <summary>
    /// Determines if the given stream is positioned at the start of a v1 LZip
    /// file, as indicated by the ASCII characters "LZIP" and a version byte
    /// of 1, followed by at least one byte.
    /// </summary>
    /// <param name="stream">The stream to read from. Must not be null.</param>
    /// <returns><c>true</c> if the given stream is an LZip file, <c>false</c> otherwise.</returns>
    public static bool IsLZipFile(Stream stream) => ValidateAndReadSize(stream) != 0;

    /// <summary>
    /// Reads the 6-byte header of the stream, and returns 0 if either the header
    /// couldn't be read or it isn't a validate LZIP header, or the dictionary
    /// size if it *is* a valid LZIP file.
    /// </summary>
    public static int ValidateAndReadSize(Stream stream)
    {
        // Read the header
        Span<byte> header = stackalloc byte[6];
        if (!stream.ReadFully(header))
        {
            return 0;
        }

        if (
            header[0] != 'L'
            || header[1] != 'Z'
            || header[2] != 'I'
            || header[3] != 'P'
            || header[4] != 1 /* version 1 */
        )
        {
            return 0;
        }
        return DecodeDictionarySize(header[5]);
    }

    private static int DecodeDictionarySize(byte encoded)
    {
        var basePower = encoded & 0x1F;
        if (basePower < 12 || basePower > 29)
        {
            return 0;
        }
        var size = (1 << basePower) - ((encoded >> 5) * (1 << (basePower - 4)));
        return size >= 4096 ? size : 0;
    }

    /// <summary>
    /// Encodes a dictionary size for the header. The format only has room for a power of two
    /// less 0 to 7 sixteenths of it, so other sizes are rounded up to the next one it can hold.
    /// </summary>
    private static byte EncodeDictionarySize(int dictionarySize)
    {
        var basePower = 12;
        while (1 << basePower < dictionarySize)
        {
            basePower++;
        }
        var sixteenths = ((1 << basePower) - dictionarySize) >> (basePower - 4);
        return (byte)((sixteenths << 5) | basePower);
    }

    private static byte[] CreateHeader(CompressionMode mode, int dictionarySize)
    {
        if (mode != CompressionMode.Compress)
        {
            throw new ArgumentException(
                "The dictionary size can only be set when compressing.",
                nameof(mode)
            );
        }
        if (dictionarySize is < MinDictionarySize or > MaxDictionarySize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dictionarySize),
                dictionarySize,
                $"The dictionary size must be between {MinDictionarySize} and {MaxDictionarySize} bytes."
            );
        }
        return [.. headerBytes.AsSpan(0, 5), EncodeDictionarySize(dictionarySize)];
    }

    // Async methods moved to LZipStream.Async.cs

    private static readonly byte[] headerBytes =
    [
        (byte)'L',
        (byte)'Z',
        (byte)'I',
        (byte)'P',
        1,
        113,
    ];

    public static void WriteHeaderSize(Stream stream) =>
        // hard coding the dictionary size encoding
        stream.Write(headerBytes, 0, 6);

    /// <summary>
    /// Creates a byte array to communicate the parameters and dictionary size to LzmaStream.
    /// </summary>
    private static byte[] GetProperties(int dictionarySize) =>
        [
            // Parameters as per http://www.nongnu.org/lzip/manual/lzip_manual.html#Stream-format
            // but encoded as a single byte in the format LzmaStream expects.
            // literal_context_bits = 3
            // literal_pos_state_bits = 0
            // pos_state_bits = 2
            93,
            // Dictionary size as 4-byte little-endian value
            (byte)(dictionarySize & 0xff),
            (byte)((dictionarySize >> 8) & 0xff),
            (byte)((dictionarySize >> 16) & 0xff),
            (byte)((dictionarySize >> 24) & 0xff),
        ];

    private static Stream? GetSeekableTrailerStream(Stream stream)
    {
        while (stream is SharpCompressStream { IsPassthrough: true } sharpCompressStream)
        {
            stream = sharpCompressStream.BaseStream();
        }

        if (stream is SeekableSharpCompressStream seekableSharpCompressStream)
        {
            stream = seekableSharpCompressStream.BaseStream();
        }

        return stream is SharpCompressStream ? null
            : stream.CanSeek ? stream
            : null;
    }

    private static bool IsProbeWrapper(Stream stream) =>
        stream is SharpCompressStream { IsPassthrough: true } sharpCompressStream
        && sharpCompressStream.BaseStream() is SharpCompressStream { IsPassthrough: false };

    private void UpdateChecksum(ReadOnlySpan<byte> buffer)
    {
        if (Mode != CompressionMode.Decompress)
        {
            return;
        }

        _seed = Crc32Stream.CalculateCrc(_crc32Table.NotNull(), _seed, buffer);
        _readCount += (ulong)buffer.Length;
    }

    /// <summary>
    /// Validates the trailer of the member that has been read to its end, and prepares to
    /// read the member after it. Returns false if there is none.
    /// </summary>
    private bool StartNextMember()
    {
        if (!SeekToTrailer())
        {
            return false;
        }

        var stream = _countingReadableSubStream.NotNull();
        Span<byte> trailer = stackalloc byte[TrailerSize];
        var hasTrailer = stream.ReadFully(trailer);
        ValidateTrailer(trailer, hasTrailer);
        if (!hasTrailer || _expectedMemberSize.HasValue)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        if (!stream.ReadFully(header) || !IsNextMember(header, out var dictionarySize))
        {
            return false;
        }

        _compressedDataStartPosition = stream.CanSeek ? stream.Position : 0;
        SetNextMember(
            LzmaStream.Create(GetProperties(dictionarySize), stream, -1, -1, leaveOpen: true)
        );
        return true;
    }

    /// <summary>
    /// Moves the input to the trailer of the current member, which has been read to its end.
    /// Returns false if there is nothing left to read.
    /// </summary>
    private bool SeekToTrailer()
    {
        if (_lastMemberEnded || Mode != CompressionMode.Decompress)
        {
            return false;
        }

        _lastMemberEnded = true;
        if (_skipTrailerValidation)
        {
            // The decoder stops right before the trailer. It has to be read to get to the
            // next member, unless this is known to be the last one.
            return !_expectedMemberSize.HasValue;
        }

        var stream = _countingReadableSubStream.NotNull();
        if (stream.CanSeek)
        {
            stream.Position = _compressedDataStartPosition + (long)GetCompressedDataSize();
        }
        return true;
    }

    private ulong GetCompressedDataSize() =>
        _expectedMemberSize - (HeaderSize + TrailerSize)
        ?? (ulong)((LzmaStream)_stream).CompressedBytesRead;

    /// <summary>
    /// Determines if the bytes after a trailer are the header of another member. Any other
    /// data there is ignored, as lzip does.
    /// </summary>
    private static bool IsNextMember(ReadOnlySpan<byte> header, out int dictionarySize)
    {
        dictionarySize = 0;
        if (!header[..4].SequenceEqual(headerBytes.AsSpan(0, 4)))
        {
            return false;
        }

        dictionarySize = header[4] == 1 ? DecodeDictionarySize(header[5]) : 0;
        if (dictionarySize == 0)
        {
            throw new InvalidFormatException("LZip member header is invalid.");
        }
        return true;
    }

    private void SetNextMember(LzmaStream stream)
    {
        _stream.Dispose();
        _stream = stream;
        _seed = Crc32Stream.DEFAULT_SEED;
        _readCount = 0;
        _lastMemberEnded = false;
    }

    private void ValidateTrailer(ReadOnlySpan<byte> trailer, bool hasTrailer)
    {
        if (_skipTrailerValidation)
        {
            return;
        }

        if (!hasTrailer)
        {
            throw new InvalidFormatException("Incomplete LZip member trailer.");
        }

        var expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(trailer);
        var expectedDataSize = BinaryPrimitives.ReadUInt64LittleEndian(trailer[4..]);
        var expectedMemberSize = BinaryPrimitives.ReadUInt64LittleEndian(trailer[12..]);

        var actualCrc = ~_seed;
        if (actualCrc != expectedCrc)
        {
            throw new InvalidFormatException(
                $"LZip CRC mismatch. Expected 0x{expectedCrc:X8}, actual 0x{actualCrc:X8}."
            );
        }

        if (_readCount != expectedDataSize)
        {
            throw new InvalidFormatException(
                $"LZip data size mismatch. Expected {expectedDataSize}, actual {_readCount}."
            );
        }

        var actualMemberSize = GetCompressedDataSize() + HeaderSize + TrailerSize;
        if (actualMemberSize != expectedMemberSize)
        {
            throw new InvalidFormatException(
                $"LZip member size mismatch. Expected {expectedMemberSize}, actual {actualMemberSize}."
            );
        }
    }
}
