using System;
using System.IO;
using SharpCompress.IO;

namespace SharpCompress.Common.Rar.Headers;

internal partial class MarkHeader : IRarHeader
{
    private const int MaxSfxOffset = 4 * 1024 * 1024;
    private const int MaxSignatureSize = 8;
    private const byte SignatureStart = 0x52;
    internal const int SfxProbeSize = MaxSfxOffset + MaxSignatureSize;

    private static ReadOnlySpan<byte> Rar4Signature => [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00];
    private static ReadOnlySpan<byte> Rar5Signature =>
        [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00];
    private static ReadOnlySpan<byte> OldSignature => [0x52, 0x45, 0x7E, 0x5E];

    internal bool OldNumberingFormat { get; private set; }

    public bool IsRar5 { get; }

    private MarkHeader(bool isRar5) => IsRar5 = isRar5;

    public HeaderType HeaderType => HeaderType.Mark;

    // A rolling buffer advertises CanSeek, but only supports seeking within its retained bytes.
    private static bool CanReadAhead(Stream stream) =>
        stream.CanSeek
        && (stream is not SharpCompressStream wrapper || wrapper.BaseStream().CanSeek);

    private static int Match(ReadOnlySpan<byte> candidate)
    {
        if (candidate.StartsWith(Rar4Signature))
        {
            return Rar4Signature.Length;
        }
        if (candidate.StartsWith(Rar5Signature))
        {
            return Rar5Signature.Length;
        }
        if (candidate.StartsWith(OldSignature))
        {
            throw new InvalidFormatException("Rar format version pre-4 is unsupported.");
        }
        return 0;
    }

    private static bool IsPartialMatch(ReadOnlySpan<byte> candidate) =>
        Rar4Signature.StartsWith(candidate)
        || Rar5Signature.StartsWith(candidate)
        || OldSignature.StartsWith(candidate);
}
