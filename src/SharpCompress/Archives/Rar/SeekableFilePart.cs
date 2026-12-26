using System.IO;
using SharpCompress.Common.Rar;
using SharpCompress.Common.Rar.Headers;

namespace SharpCompress.Archives.Rar;

internal class SeekableFilePart : RarFilePart
{
    private readonly Stream _stream;

    internal SeekableFilePart(
        MarkHeader mh,
        FileHeader fh,
        int index,
        Stream stream,
        string? password,
        Rar5KeyCache keyCache
    )
        : base(mh, fh, index, password, keyCache) => _stream = stream;

    internal override Stream GetCompressedStream()
    {
        _stream.Position = FileHeader.DataStartPosition;
        return _stream;
    }

    internal override string FilePartName => "Unknown Stream - File Entry: " + FileHeader.FileName;
}
