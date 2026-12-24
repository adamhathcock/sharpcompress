using System.IO;
using SharpCompress.Common.Rar;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.Crypto;

namespace SharpCompress.Readers.Rar;

internal class NonSeekableStreamFilePart : RarFilePart
{
    private readonly BlockTransformer? _decryptor;

    internal NonSeekableStreamFilePart(
        MarkHeader mh,
        FileHeader fh,
        int index,
        string? password,
        Rar5KeyCache keyCache
    )
        : base(mh, fh, index, password, keyCache)
    {
        // Report a wrong password when the reader moves to the file, not when it reads the data.
        // A part that continues a file is read with the decryptor of the first part.
        if (!fh.IsSplitBefore)
        {
            _decryptor = base.CreateDecryptor();
        }
    }

    internal override Stream? GetCompressedStream() => FileHeader.PackedStream;

    internal override Stream? GetRawStream() => FileHeader.PackedStream;

    internal override BlockTransformer? CreateDecryptor() => _decryptor ?? base.CreateDecryptor();

    internal override string FilePartName => "Unknown Stream - File Entry: " + FileHeader.FileName;
}
