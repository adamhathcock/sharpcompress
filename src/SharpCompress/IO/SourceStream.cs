using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SharpCompress.IO;

public partial class SourceStream : Stream, IStreamStack
{
    Stream IStreamStack.BaseStream() => _streams[_stream];

    private long _prevSize;
    private readonly List<FileInfo> _files;
    private readonly List<Stream> _streams;

    // Parts are read-only archive volumes, so each part's length is read once. Reads query it on every call,
    // and Stream.Length can be a system call per access (fstat for a FileStream on Unix, a server round trip on NFS).
    private readonly List<long?> _lengths;
    private List<long>? _partEnds;
    private readonly Func<int, FileInfo?>? _getFilePart;
    private readonly Func<int, Stream?>? _getStreamPart;
    private int _stream;
    private byte[]? singleByte;

    public override int ReadByte() => this.ReadSingleByte(ref singleByte);

#if !LEGACY_DOTNET
    public override int Read(Span<byte> buffer)
    {
        // Preserve dispatch to Read(byte[], int, int) for derived streams.
        if (GetType() != typeof(SourceStream))
        {
            return base.Read(buffer);
        }

        int total = 0;
        while (!buffer.IsEmpty)
        {
            var part = Current;
            long length = CurrentLength;
            int count = (int)Math.Min(buffer.Length, length - part.Position);
            int read = part.Read(buffer.Slice(0, count));
            total += read;
            buffer = buffer.Slice(read);

            if (!IsVolumes && !buffer.IsEmpty && part.Position == length)
            {
                if (!TryAdvancePart(length))
                {
                    break;
                }
            }
            else if (read == 0)
            {
                break;
            }
        }
        return total;
    }
#endif

    private bool TryAdvancePart(long previousLength)
    {
        if (!SetStream(_stream + 1))
        {
            return false;
        }
        _prevSize += previousLength;
        Current.Seek(0, SeekOrigin.Begin);
        return true;
    }

    public SourceStream(FileInfo file, Func<int, FileInfo?> getPart, ReaderOptions options)
        : this(null, null, file, getPart, options) { }

    public SourceStream(Stream stream, Func<int, Stream?> getPart, ReaderOptions options)
        : this(stream, getPart, null, null, options) { }

    private SourceStream(
        Stream? stream,
        Func<int, Stream?>? getStreamPart,
        FileInfo? file,
        Func<int, FileInfo?>? getFilePart,
        ReaderOptions options
    )
    {
        ReaderOptions = file is null ? options : options with { LeaveStreamOpen = false };
        _files = new List<FileInfo>();
        _streams = new List<Stream>();
        _lengths = new List<long?>();
        IsFileMode = file != null;
        IsVolumes = false;

        if (!IsFileMode)
        {
            _streams.Add(stream!);
            _lengths.Add(null);
            _getStreamPart = getStreamPart;
            _getFilePart = _ => null;
            if (stream is FileStream fileStream)
            {
                _files.Add(new FileInfo(fileStream.Name));
            }
        }
        else
        {
            _files.Add(file!);
            _streams.Add(ArchiveFile.OpenRead(_files[0], ReaderOptions));
            _lengths.Add(null);
            _getFilePart = getFilePart;
            _getStreamPart = _ => null;
        }
        _stream = 0;
        _prevSize = 0;
    }

    public void LoadAllParts()
    {
        for (var i = 1; SetStream(i); i++) { }
        SetStream(0);
    }

    public bool IsVolumes { get; set; }

    public ReaderOptions ReaderOptions { get; }
    public bool IsFileMode { get; }

    public IEnumerable<FileInfo> Files => _files;
    public IEnumerable<Stream> Streams => _streams;

    private Stream Current => _streams[_stream];

    private long CurrentLength => GetLength(_stream);

    private long GetLength(int index) => _lengths[index] ??= _streams[index].Length;

    public bool LoadStream(int index) //ensure all parts to id are loaded
    {
        while (_streams.Count <= index)
        {
            if (IsFileMode)
            {
                var f = _getFilePart.NotNull("GetFilePart is null")(_streams.Count);
                if (f == null)
                {
                    _stream = _streams.Count - 1;
                    return false;
                }
                //throw new Exception($"File part {idx} not available.");
                _files.Add(f);
                _streams.Add(ArchiveFile.OpenRead(_files.Last(), ReaderOptions));
                _lengths.Add(null);
            }
            else
            {
                var s = _getStreamPart.NotNull("GetStreamPart is null")(_streams.Count);
                if (s == null)
                {
                    _stream = _streams.Count - 1;
                    return false;
                }
                //throw new Exception($"Stream part {idx} not available.");
                _streams.Add(s);
                _lengths.Add(null);
                if (s is FileStream stream)
                {
                    _files.Add(new FileInfo(stream.Name));
                }
            }
        }
        return true;
    }

    public bool SetStream(int idx) //allow caller to switch part in multipart
    {
        if (LoadStream(idx))
        {
            _stream = idx;
        }

        return _stream == idx;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length
    {
        get
        {
            if (IsVolumes)
            {
                return CurrentLength;
            }
            if (_partEnds is not null && _partEnds.Count == _streams.Count)
            {
                return _partEnds[_partEnds.Count - 1];
            }

            long length = 0;
            for (var i = 0; i < _streams.Count; i++)
            {
                length += GetLength(i);
            }
            return length;
        }
    }

    public override long Position
    {
        get => _prevSize + Current.Position; //_prevSize is 0 for multi-volume
        set => Seek(value, SeekOrigin.Begin);
    }

    public override void Flush() => Current.Flush();

    public override long Seek(long offset, SeekOrigin origin)
    {
        var pos = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            SeekOrigin.End => Length + offset,
            _ => Position,
        };

        _prevSize = 0;
        if (!IsVolumes)
        {
            if (pos <= GetLength(0))
            {
                _stream = 0;
            }
            else
            {
                SelectPart(pos);
            }
        }

        if (pos != _prevSize + Current.Position)
        {
            Current.Seek(pos - _prevSize, SeekOrigin.Begin);
        }

        return pos;
    }

    private void SelectPart(long pos)
    {
        // Index only the prefix that a seek has actually visited. Reading ahead
        // here could open another volume or query a remote stream's length.
        var ends = _partEnds ??= new List<long> { GetLength(0) };
        if (_stream > 0 && _stream < ends.Count && pos > ends[_stream - 1] && pos <= ends[_stream])
        {
            _prevSize = ends[_stream - 1];
            return;
        }

        while (pos > ends[ends.Count - 1])
        {
            _prevSize = ends[ends.Count - 1];
            if (!SetStream(ends.Count))
            {
                throw new ArchiveOperationException(
                    $"Cannot seek to position {pos}. End of stream reached at position {_prevSize}."
                );
            }
            var length = CurrentLength;
            if (length == 0 && GetLength(_stream - 1) == 0)
            {
                throw new ArchiveOperationException(
                    $"Cannot seek to position {pos}. Encountered zero-length streams at position {_prevSize}."
                );
            }
            ends.Add(_prevSize + length);
        }

        // An exact boundary belongs to the preceding part, even if several
        // entries have the same end offset because a part is empty.
        var low = 1;
        var high = ends.Count - 1;
        while (low < high)
        {
            var mid = low + ((high - low) >> 1);
            if (ends[mid] < pos)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }
        _stream = low;
        _prevSize = ends[low - 1];
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override void Close()
    {
        if (!ReaderOptions.LeaveStreamOpen) //close if file mode or options specify it
        {
            foreach (var stream in _streams)
            {
                try
                {
                    stream.Dispose();
                }
                catch
                {
                    // ignored
                }
            }
            _streams.Clear();
            _lengths.Clear();
            _partEnds = null;
            _files.Clear();
        }
    }

    protected override void Dispose(bool disposing)
    {
        Close();
        base.Dispose(disposing);
    }
}
