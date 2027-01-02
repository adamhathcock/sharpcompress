using SharpCompress.Crypto;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Rar;

internal abstract class MultiVolumeReadOnlyStreamBase : AsyncDisposableStream
{
    public byte[]? CurrentCrc { get; protected set; }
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

    /// <summary>
    /// Gets the key of <see cref="CurrentCrc"/> when that is a MAC, or null when it is a plain
    /// checksum. In a file that is split into volumes, only the last header has a MAC.
    /// </summary>
    internal abstract byte[]? GetHashKey();
}
