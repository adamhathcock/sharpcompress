using System.IO;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.Crypto;

namespace SharpCompress.Common.Rar;

/// <summary>
/// This represents a single file part that exists in a rar volume.  A compressed file is one or many file parts that are spread across one or may rar parts.
/// </summary>
internal abstract class RarFilePart : FilePart
{
    private readonly string? _password;
    private readonly Rar5KeyCache _keyCache;

    internal RarFilePart(
        MarkHeader mh,
        FileHeader fh,
        int index,
        string? password,
        Rar5KeyCache keyCache
    )
        : base(fh.ArchiveEncoding)
    {
        MarkHeader = mh;
        FileHeader = fh;
        Index = index;
        _password = password;
        _keyCache = keyCache;
    }

    internal MarkHeader MarkHeader { get; }

    internal FileHeader FileHeader { get; }

    internal override Stream? GetRawStream() => null;

    /// <summary>
    /// Creates the decryptor for the file that starts in this part, or null when the file is not
    /// encrypted. RAR encrypts a file as one AES-CBC stream before it splits the file into volumes,
    /// so the parts are not encrypted on their own and can end inside an AES block.
    /// </summary>
    internal virtual BlockTransformer? CreateDecryptor()
    {
        if (FileHeader.R4Salt is { } salt)
        {
            return new BlockTransformer(new CryptKey3(_password).Transformer(salt));
        }

        if (FileHeader.Rar5CryptoInfo is { } cryptoInfo)
        {
            var cryptKey = new CryptKey5(_password, cryptoInfo, _keyCache);
            return new BlockTransformer(cryptKey.Transformer(cryptoInfo.Salt));
        }

        return null;
    }

    /// <summary>
    /// Gets the key for <see cref="Rar5ChecksumMac"/>, or null when the header has a plain checksum.
    /// </summary>
    internal byte[]? GetHashKey() =>
        FileHeader.Rar5CryptoInfo is { UseHashKey: true } cryptoInfo
            ? _keyCache.GetKeys(_password ?? "", cryptoInfo.Salt, cryptoInfo.LG2Count)[1]
            : null;
}
