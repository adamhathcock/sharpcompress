using SharpCompress.Common.Rar.Headers;
using SharpCompress.Crypto;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Rar;

internal abstract class MultiVolumeReadOnlyStreamBase : AsyncDisposableStream
{
    internal FileHeader CurrentHeader { get; private protected set; } = null!;
    public byte[]? CurrentCrc => CurrentHeader.FileCrc;
    internal abstract bool PartConsumed { get; }

    /// <summary>
    /// Whether the data of every part is consumed.
    /// </summary>
    internal abstract bool AllPartsConsumed { get; }

    /// <summary>
    /// Decrypts the joined data of all parts, or null when the file is not encrypted. unrar keeps one
    /// decryption state for all volumes too (ComprDataIO::UnpRead in reference/unrar/rdwrfn.cpp).
    /// </summary>
    internal BlockTransformer? Decryptor { get; private protected set; }
}
