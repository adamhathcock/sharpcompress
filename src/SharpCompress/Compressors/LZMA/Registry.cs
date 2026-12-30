using System;
using System.IO;
using System.Linq;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Compressors.Deflate64;
using SharpCompress.Compressors.Filters;
using SharpCompress.Compressors.LZMA.Utilities;
using SharpCompress.Compressors.PPMd;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.IO;

namespace SharpCompress.Compressors.LZMA;

internal static partial class DecoderRegistry
{
    private const uint K_COPY = 0x0;
    private const uint K_DELTA = 0x3;
    private const uint K_LZMA2 = 0x21;
    private const uint K_LZMA = 0x030101;
    private const uint K_PPMD = 0x030401;
    private const uint K_BCJ = 0x03030103;
    private const uint K_BCJ2 = 0x0303011B;
    private const uint K_PPC = 0x03030205;
    private const uint K_IA64 = 0x03030401;
    private const uint K_ARM = 0x03030501;
    private const uint K_ARMT = 0x03030701;
    private const uint K_SPARC = 0x03030805;
    private const uint K_ARM64 = 0x0A;
    private const uint K_RISCV = 0x0B;
    private const uint K_DEFLATE = 0x040108;
    private const uint K_DEFLATE64 = 0x040109;
    private const uint K_B_ZIP2 = 0x040202;
    private const uint K_ZSTD = 0x4F71101;

    // The header may omit a coder's properties or store fewer bytes than its decoder reads.
    // LZMA reads lc/lp/pb and a 4 byte dictionary size, LZMA2 and Delta read one byte.
    private static byte[] RequireProperties(byte[]? info, int minLength, string method) =>
        info is not null && info.Length >= minLength
            ? info
            : throw new InvalidFormatException(
                $"7z {method} properties must be at least {minLength} byte{(minLength == 1 ? "" : "s")}."
            );

    // LzmaStream picks LZMA2 for properties shorter than 5 bytes, so an LZMA coder with short
    // properties must be rejected here rather than decoded as LZMA2.
    internal static byte[] RequireLzmaProperties(CMethodId id, byte[]? info) =>
        id._id == K_LZMA2
            ? RequireProperties(info, 1, "LZMA2")
            : RequireProperties(info, 5, "LZMA");

    internal static Stream CreateDecoderStream(
        CMethodId id,
        Stream[] inStreams,
        byte[]? info,
        IPasswordProvider pass,
        long limit
    )
    {
        CheckInputCount(id, inStreams);
        switch (id._id)
        {
            case K_COPY:
                if (info != null)
                {
                    throw new NotSupportedException();
                }
                return inStreams.Single();
            case K_DELTA:
                return new DeltaFilter(
                    false,
                    inStreams.Single(),
                    RequireProperties(info, 1, "Delta")
                );
            case K_LZMA:
            case K_LZMA2:
                return LzmaStream.Create(
                    RequireLzmaProperties(id, info),
                    inStreams.Single(),
                    -1,
                    limit
                );
            case CMethodId.K_AES_ID:
                // AesDecoderStream rejects empty properties after its password check.
                return new AesDecoderStream(inStreams.Single(), info ?? [], pass, limit);
            case K_BCJ:
                return new BCJFilter(false, inStreams.Single());
            case K_BCJ2:
                return new Bcj2DecoderStream(inStreams);
            case K_PPC:
                return new BCJFilterPPC(false, inStreams.Single());
            case K_IA64:
                return new BCJFilterIA64(false, inStreams.Single());
            case K_ARM:
                return new BCJFilterARM(false, inStreams.Single());
            case K_ARMT:
                return new BCJFilterARMT(false, inStreams.Single());
            case K_SPARC:
                return new BCJFilterSPARC(false, inStreams.Single());
            case K_ARM64:
                return new BCJFilterARM64(false, inStreams.Single());
            case K_RISCV:
                return new BCJFilterRISCV(false, inStreams.Single());
            case K_B_ZIP2:
                return BZip2Stream.Create(inStreams.Single(), CompressionMode.Decompress, true);
            case K_PPMD:
                // 7z PPMd data has no end mark and filters read ahead, so stop at the unpacked size.
                return new ReadOnlySubStream(
                    PpmdStream.Create(PpmdProperties.FromSevenZip(info), inStreams.Single(), false),
                    limit,
                    leaveOpen: false
                );
            case K_DEFLATE:
                return new DeflateStream(inStreams.Single(), CompressionMode.Decompress);
            case K_DEFLATE64:
                return new Deflate64Stream(inStreams.Single(), CompressionMode.Decompress);
            case K_ZSTD:
                return new DecompressionStream(inStreams.Single());
            default:
                throw new NotSupportedException();
        }
    }

    // The header sets each coder's input count. Every method except BCJ2 reads exactly one input.
    private static void CheckInputCount(CMethodId id, Stream[] inStreams)
    {
        if (id._id != K_BCJ2 && inStreams.Length != 1)
        {
            throw new InvalidFormatException(
                $"7z coder {id._id:X} must have one input stream, not {inStreams.Length}."
            );
        }
    }
}
