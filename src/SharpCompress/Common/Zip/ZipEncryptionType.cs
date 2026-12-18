namespace SharpCompress.Common.Zip;

/// <summary>Encryption applied to ZIP file entries.</summary>
public enum ZipEncryptionType
{
    /// <summary>No encryption unless a password is supplied, in which case AES-256 is used.</summary>
    None,

    /// <summary>Legacy ZipCrypto for compatibility with older tools. Provides weak protection.</summary>
    PkwareTraditional,

    /// <summary>WinZip AES-256 (AE-2).</summary>
    Aes256,

    /// <summary>WinZip AES-128 (AE-2).</summary>
    Aes128,
}
