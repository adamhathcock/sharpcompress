#nullable disable

#if !LEGACY_DOTNET
using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using SharpCompress.Compressors.LZMA.LZ;

namespace SharpCompress.Compressors.LZMA;

// Fast LZMA decode path used on .NET targets that support it (everything except
// net48/netstandard2.0/netstandard2.1, see LEGACY_DOTNET). This mirrors the design of the
// reference LZMA SDK / 7-Zip C decoder (LzmaDec.c): probabilities are stored in flat ushort
// arrays (instead of arrays of BitDecoder structs reached through nested decoder objects),
// range/code/dictionary-position/input-buffer-position are kept in local variables (pinned
// with `fixed` and accessed through raw pointers, exactly like the C reference's `probs`/
// `dic`/`buf` locals) for the duration of the decode loop, instead of being re-read from
// object fields - and re-bounds-checked - on every bit. Compressed input is consumed from a
// buffered reader (RangeCoder.Decoder's fast buffer) instead of one virtual Stream.ReadByte()
// call per byte.
//
// These tables are separate from (and not kept in sync with) the BitDecoder-based tables used
// by scalar/per-symbol async decoding (LzmaDecoder.Async.cs). Modern LZMA2 async streams also
// use this fast bank after asynchronously buffering a bounded compressed chunk.
// Both sets are kept up to date by SetDecoderProperties/Init, so either decode path can be used
// on a given Decoder instance, as long as sync and async decoding are not interleaved on the
// same instance.
public partial class Decoder
{
    private const int KNumMoveBitsFast = 5;

    // Bias used by the branchless probability-update formula in DecodeBitFast (see there for
    // the derivation): (1 << KNumMoveBitsFast) - 1.
    private const int KBitModelOffsetFast = (1 << KNumMoveBitsFast) - 1;

    // Choice/Choice2 flags followed by Low (16 posStates * 8 symbols), Mid (16 posStates * 8
    // symbols) and High (256 symbols) trees, laid out contiguously rather than reusing 7-Zip's
    // overlapping ASM-oriented addressing, to keep the arithmetic straightforward and safe.
    private const int LenChoiceIndex = 0;
    private const int LenChoice2Index = 1;
    private const int LenLowBase = 2;
    private const int LenLowStride = 1 << Base.K_NUM_LOW_LEN_BITS; // 8
    private const int LenLowSize = (int)Base.K_NUM_POS_STATES_MAX * LenLowStride; // 128
    private const int LenMidBase = LenLowBase + LenLowSize;
    private const int LenMidStride = 1 << Base.K_NUM_MID_LEN_BITS; // 8
    private const int LenMidSize = (int)Base.K_NUM_POS_STATES_MAX * LenMidStride; // 128
    private const int LenHighBase = LenMidBase + LenMidSize;
    private const int LenHighSize = 1 << Base.K_NUM_HIGH_LEN_BITS; // 256
    private const int LenProbsSize = LenHighBase + LenHighSize;

    private const int IsRepOffset = (int)Base.K_NUM_STATES << Base.K_NUM_POS_STATES_BITS_MAX;
    private const int IsRepG0Offset = IsRepOffset + (int)Base.K_NUM_STATES;
    private const int IsRepG1Offset = IsRepG0Offset + (int)Base.K_NUM_STATES;
    private const int IsRepG2Offset = IsRepG1Offset + (int)Base.K_NUM_STATES;
    private const int IsRep0LongOffset = IsRepG2Offset + (int)Base.K_NUM_STATES;
    private const int PosSlotOffset = IsRep0LongOffset + IsRepOffset;
    private const int PosDecodersOffset =
        PosSlotOffset + ((int)Base.K_NUM_LEN_TO_POS_STATES << Base.K_NUM_POS_SLOT_BITS);
    private const int PosAlignOffset =
        PosDecodersOffset + (int)(Base.K_NUM_FULL_DISTANCES - Base.K_END_POS_MODEL_INDEX);
    private const int LenProbsOffset = PosAlignOffset + (1 << Base.K_NUM_ALIGN_BITS);
    private const int RepLenProbsOffset = LenProbsOffset + LenProbsSize;
    private const int LiteralOffset = RepLenProbsOffset + LenProbsSize;

    // Fixed probabilities precede literals in one rental. For default properties the
    // whole bank fits a 16 KiB bucket, avoiding a separate rounded-up literal rental.
    private ushort[] _fLiteral;

    private int _fLiteralNumPrevBits = -1;
    private int _fLiteralNumPosBits = -1;
    private uint _fLiteralPosMask;

    private void CreateFastModel(int lp, int lc)
    {
        if (_fLiteralNumPrevBits != lc || _fLiteralNumPosBits != lp)
        {
            var numStates = (uint)1 << (lc + lp);
            var required = checked(LiteralOffset + (int)(numStates * 0x300));
            if (_fLiteral is null || _fLiteral.Length < required || _fLiteral.Length / 2 > required)
            {
                var replacement = ArrayPool<ushort>.Shared.Rent(required);
                if (_fLiteral is not null)
                {
                    ArrayPool<ushort>.Shared.Return(_fLiteral);
                }
                _fLiteral = replacement;
            }
            _fLiteralNumPrevBits = lc;
            _fLiteralNumPosBits = lp;
            _fLiteralPosMask = ((uint)1 << lp) - 1;
        }
    }

    private void InitFastModel()
    {
        const ushort probInit = (ushort)(RangeCoder.BitDecoder.K_BIT_MODEL_TOTAL >> 1);
        Array.Fill(
            _fLiteral,
            probInit,
            0,
            LiteralOffset + (0x300 << (_fLiteralNumPrevBits + _fLiteralNumPosBits))
        );
    }

    // Mutable range-coder state threaded through the decode helpers below as a single `ref`
    // parameter (instead of one `ref` per field), pinned to the RangeCoder.Decoder's fast
    // input buffer for the duration of one CodeFast call. Consumed byte count is batched into
    // RangeCoder.Decoder._total only when the local buffer is refilled/at call exit, instead
    // of touching that field on every single byte.
    private unsafe struct FastRangeState
    {
        public uint Range;
        public uint Code;
        public byte* InBuf;
        public int InPos;
        public int InLen;
        public long Consumed;
        public RangeCoder.Decoder RangeDecoder;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte ReadByte()
        {
            if (InPos >= InLen)
            {
                RangeDecoder.FastBufferPos = InPos;
                RangeDecoder.AddTotal(Consumed);
                Consumed = 0;
                RangeDecoder.RefillFast();
                InPos = RangeDecoder.FastBufferPos;
                InLen = RangeDecoder.FastBufferLen;
            }
            Consumed++;
            return InBuf[InPos++];
        }
    }

    // Mutable dictionary/output-window state, pinned to the OutWindow's circular buffer for
    // the duration of one CodeFast call. Mirrors dicPos/dic being plain locals in the
    // reference 7-Zip C decoder instead of being re-read from the OutWindow object.
    private unsafe struct FastOutState
    {
        public byte* Dic;
        public int Pos;
        public long Total;
        public int WindowSize;
        public long Limit;
        public OutWindow OutWindow;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly byte GetByte(int distance)
        {
            if (Total == 0 && distance == 0)
            {
                return 0;
            }
            // A previous decoding failure can leave a rep distance outside the dictionary.
            // Unlike a managed array access, this pointer read has no implicit bounds check.
            if ((uint)distance >= (uint)WindowSize)
            {
                throw new DataErrorException();
            }
            var p = Pos - distance - 1;
            if (p < 0)
            {
                p += WindowSize;
            }
            return Dic[p];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void PutByte(byte value)
        {
            Dic[Pos++] = value;
            Total++;
            if (Pos >= WindowSize)
            {
                // Rare (once per dictionary-size worth of output): sync locals back, let
                // OutWindow flush the pending bytes out to the underlying stream and wrap
                // its position, then reload the (now wrapped) position.
                OutWindow.FastPos = Pos;
                OutWindow.FastTotal = Total;
                OutWindow.FastFlush();
                Pos = OutWindow.FastPos;
            }
        }

        public void CopyBlock(int distance, int len)
        {
            if ((uint)distance >= (uint)WindowSize || (uint)distance >= Total)
            {
                throw new DataErrorException();
            }
            var rem = len;
            var p = (distance < Pos ? Pos : Pos + WindowSize) - distance - 1;
            var targetSize =
                (Pos < WindowSize && Total < Limit) ? (int)Math.Min(rem, Limit - Total) : 0;
            int fastSize;
            if (distance == 0 && targetSize >= 16)
            {
                // A distance of one byte repeats the previous byte. Fill the run
                // in bulk while respecting the caller's output and dictionary limits.
                fastSize = Math.Min(WindowSize - Pos, targetSize);
                new Span<byte>(Dic + Pos, fastSize).Fill(Dic[p]);
            }
            else
            {
                var sizeUntilWindowEnd = Math.Min(WindowSize - Pos, WindowSize - p);
                var sizeUntilOverlap = Math.Abs(p - Pos);
                fastSize = Math.Min(Math.Min(sizeUntilWindowEnd, sizeUntilOverlap), targetSize);
                if (fastSize >= 2)
                {
                    Buffer.MemoryCopy(Dic + p, Dic + Pos, fastSize, fastSize);
                }
                else
                {
                    fastSize = 0;
                }
            }
            if (fastSize != 0)
            {
                Pos += fastSize;
                p += fastSize;
                Total += fastSize;
                if (Pos >= WindowSize)
                {
                    OutWindow.FastPos = Pos;
                    OutWindow.FastTotal = Total;
                    OutWindow.FastFlush();
                    Pos = OutWindow.FastPos;
                }
                rem -= fastSize;
            }
            while (rem > 0 && Pos < WindowSize && Total < Limit)
            {
                if (p >= WindowSize)
                {
                    p = 0;
                }
                PutByte(Dic[p++]);
                rem--;
            }
            OutWindow.SetPendingFast(distance, rem);
        }
    }

    internal unsafe bool CodeFast(
        int dictionarySize,
        OutWindow outWindow,
        RangeCoder.Decoder rangeDecoder
    )
    {
        if (!fastModelsReady)
        {
            CreateFastModel(literalPosBits, literalContextBits);
            InitFastModel();
            fastModelsReady = true;
        }
        do
        {
            outWindow.CopyPending();
            if (!outWindow.HasSpace)
            {
                return false;
            }
            // Grow only after filling the current allocation, and never while it is pinned.
            outWindow.EnsureFastCapacity();
            if (CodeFastCore(dictionarySize, outWindow, rangeDecoder))
            {
                return true;
            }
        } while (outWindow.HasSpace);
        return false;
    }

    private unsafe bool CodeFastCore(
        int dictionarySize,
        OutWindow outWindow,
        RangeCoder.Decoder rangeDecoder
    )
    {
        var dictionarySizeCheck = Math.Max(dictionarySize, 1);
        var dic = outWindow.FastBuffer;
        var inBuf = rangeDecoder.FastBufferArray;
        bool result;

        fixed (byte* pDic = dic)
        fixed (byte* pIn = inBuf)
        fixed (ushort* pIsMatch = _fLiteral)
        {
            var pIsRep = pIsMatch + IsRepOffset;
            var pIsRepG0 = pIsMatch + IsRepG0Offset;
            var pIsRepG1 = pIsMatch + IsRepG1Offset;
            var pIsRepG2 = pIsMatch + IsRepG2Offset;
            var pIsRep0Long = pIsMatch + IsRep0LongOffset;
            var pPosSlot = pIsMatch + PosSlotOffset;
            var pPosDecoders = pIsMatch + PosDecodersOffset;
            var pPosAlign = pIsMatch + PosAlignOffset;
            var pLenProbs = pIsMatch + LenProbsOffset;
            var pRepLenProbs = pIsMatch + RepLenProbsOffset;
            var pLiteral = pIsMatch + LiteralOffset;
            var rs = new FastRangeState
            {
                Range = rangeDecoder._range,
                Code = rangeDecoder._code,
                InBuf = pIn,
                InPos = rangeDecoder.FastBufferPos,
                InLen = rangeDecoder.FastBufferLen,
                Consumed = 0,
                RangeDecoder = rangeDecoder,
            };
            var os = new FastOutState
            {
                Dic = pDic,
                Pos = outWindow.FastPos,
                Total = outWindow.FastTotal,
                WindowSize = outWindow.FastWindowSize,
                // Stop at the usable history boundary even if the pool supplied a larger array.
                Limit = Math.Min(
                    outWindow.FastLimit,
                    outWindow.FastTotal + (outWindow.FastUsableCapacity - outWindow.FastPos)
                ),
                OutWindow = outWindow,
            };

            result = false;
            while (os.Pos < os.WindowSize && os.Total < os.Limit)
            {
                var posState = (uint)os.Total & _posStateMask;
                var stateIndex = (int)_state._index;
                // (stateIndex << K_NUM_POS_STATES_BITS_MAX) + posState is used both as the
                // IsMatch index and (numerically identical) the IsRep0Long/"short rep" index.
                var matchIndex = (int)((stateIndex << Base.K_NUM_POS_STATES_BITS_MAX) + posState);

                // prevByte/matchByte only depend on os.Pos/_rep0, both already fixed from the
                // previous iteration - independent of the upcoming (unavoidably branchy, since
                // it changes the whole loop-body shape) IsMatch dispatch below. Issuing these
                // dictionary reads before that branch resolves lets their load latency overlap
                // with the IsMatch bit-decode arithmetic instead of stalling right after the
                // branch, where they'd otherwise sit on the critical path. (Tried hoisting the
                // literal-tree base-index/root-probability computation the same way too, but it
                // regressed ~1s - that computation is heavy enough that doing it unconditionally
                // on every iteration, including non-literal ones, outweighs the latency-hiding
                // benefit; kept lazy, computed only once IsMatch resolves to 0.)
                var isCharState = _state.IsCharState();
                // Validate before the speculative matched-literal read, not only when a
                // newly decoded match is copied. In particular, retries can retain _rep0.
                if (!isCharState && (_rep0 >= os.Total || _rep0 >= dictionarySizeCheck))
                {
                    throw new DataErrorException();
                }
                var prevByte = os.GetByte(0);
                var matchByte = isCharState ? (byte)0 : os.GetByte((int)_rep0);

                // Split compare/update (mirrors ASM's IF_BIT_x_NOUP + deferred UPDATE_0/
                // UPDATE_1): the probability write only happens once we know which arm we're
                // in, interleaved with that arm's own independent setup work below, instead of
                // being on the decode's own critical path.
                var probIsMatch = pIsMatch[matchIndex];
                var isMatchSymbol = DecodeBitFastNoUpdate(ref rs, probIsMatch, out var isMatchMask);

                if (isMatchSymbol == 0)
                {
                    UpdateProbFast(pIsMatch + matchIndex, probIsMatch, isMatchMask);
                    var literalP =
                        pLiteral + (int)GetFastLiteralBaseIndex((uint)os.Total, prevByte);
                    var firstIndex = isCharState
                        ? 1u
                        : (uint)((((matchByte >> 7) & 1) + 1) << 8) + 1;
                    var firstProb = (uint)literalP[firstIndex];
                    var b = isCharState
                        ? LiteralDecodeNormalFast(ref rs, literalP, firstProb)
                        : LiteralDecodeWithMatchByteFast(
                            ref rs,
                            literalP,
                            matchByte,
                            firstIndex,
                            firstProb
                        );
                    os.PutByte(b);
                    _state.UpdateChar();
                    continue;
                }

                UpdateProbFast(pIsMatch + matchIndex, probIsMatch, isMatchMask);

                uint len;
                if (DecodeBitFast(ref rs, pIsRep, stateIndex) == 1)
                {
                    if (DecodeBitFast(ref rs, pIsRepG0, stateIndex) == 0)
                    {
                        if (DecodeBitFast(ref rs, pIsRep0Long, matchIndex) == 0)
                        {
                            if (_rep0 >= os.Total || _rep0 >= dictionarySizeCheck)
                            {
                                throw new DataErrorException();
                            }
                            _state.UpdateShortRep();
                            os.PutByte(os.GetByte((int)_rep0));
                            continue;
                        }
                    }
                    else
                    {
                        uint distance;
                        if (DecodeBitFast(ref rs, pIsRepG1, stateIndex) == 0)
                        {
                            distance = _rep1;
                        }
                        else
                        {
                            if (DecodeBitFast(ref rs, pIsRepG2, stateIndex) == 0)
                            {
                                distance = _rep2;
                            }
                            else
                            {
                                distance = _rep3;
                                _rep3 = _rep2;
                            }
                            _rep2 = _rep1;
                        }
                        _rep1 = _rep0;
                        _rep0 = distance;
                    }
                    len = LenDecodeFast(ref rs, pRepLenProbs, posState) + Base.K_MATCH_MIN_LEN;
                    _state.UpdateRep();
                }
                else
                {
                    _rep3 = _rep2;
                    _rep2 = _rep1;
                    _rep1 = _rep0;
                    len = Base.K_MATCH_MIN_LEN + LenDecodeFast(ref rs, pLenProbs, posState);
                    _state.UpdateMatch();
                    var posSlot = BitTreeDecodeFast(
                        ref rs,
                        pPosSlot,
                        (int)(Base.GetLenToPosState(len) << Base.K_NUM_POS_SLOT_BITS),
                        Base.K_NUM_POS_SLOT_BITS
                    );
                    if (posSlot >= Base.K_START_POS_MODEL_INDEX)
                    {
                        var numDirectBits = (int)((posSlot >> 1) - 1);
                        _rep0 = (2 | (posSlot & 1)) << numDirectBits;
                        if (posSlot < Base.K_END_POS_MODEL_INDEX)
                        {
                            _rep0 += BitTreeReverseDecodeFast(
                                ref rs,
                                pPosDecoders,
                                (int)(_rep0 - posSlot - 1),
                                numDirectBits
                            );
                        }
                        else
                        {
                            _rep0 +=
                                DecodeDirectBitsFast(ref rs, numDirectBits - Base.K_NUM_ALIGN_BITS)
                                << Base.K_NUM_ALIGN_BITS;
                            _rep0 += BitTreeReverseDecodeFast(
                                ref rs,
                                pPosAlign,
                                0,
                                Base.K_NUM_ALIGN_BITS
                            );
                        }
                    }
                    else
                    {
                        _rep0 = posSlot;
                    }
                }

                if (_rep0 >= os.Total || _rep0 >= dictionarySizeCheck)
                {
                    if (_rep0 == 0xFFFFFFFF)
                    {
                        result = true;
                        break;
                    }
                    rangeDecoder._range = rs.Range;
                    rangeDecoder._code = rs.Code;
                    rangeDecoder.FastBufferPos = rs.InPos;
                    rangeDecoder.AddTotal(rs.Consumed);
                    outWindow.FastPos = os.Pos;
                    outWindow.FastTotal = os.Total;
                    throw new DataErrorException();
                }
                os.CopyBlock((int)_rep0, (int)len);
            }

            rangeDecoder._range = rs.Range;
            rangeDecoder._code = rs.Code;
            rangeDecoder.FastBufferPos = rs.InPos;
            rangeDecoder.AddTotal(rs.Consumed);
            outWindow.FastPos = os.Pos;
            outWindow.FastTotal = os.Total;
        }

        return result;
    }

    // Core of DecodeBitFast, factored out so the bit-tree/literal decoders below can pass in a
    // probability that was already loaded (prefetched) by the *previous* tree level instead of
    // loading it here, and can read back `mask` to select their own prefetched next-level
    // probability without an extra branch. `probSlot` must point at the array slot the caller
    // read `prob` from, for the write-back.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe uint DecodeBitFastCore(
        ref FastRangeState rs,
        ushort* probSlot,
        uint prob,
        out uint mask
    )
    {
        var range = rs.Range;
        var bound = (range >> RangeCoder.BitDecoder.K_NUM_BIT_MODEL_TOTAL_BITS) * prob;

        // Branchless bit decode + probability update, mirroring 7-Zip's ASM decoder
        // (Asm/x86/LzmaDecOpt.asm) rather than the reference C decoder's data-dependent
        // `if`: both possible next-states are computed unconditionally and combined via an
        // all-ones/all-zeros mask (the software equivalent of the ASM's cmovae/cmovb),
        // instead of branching on a comparison whose outcome is close to 50/50 for
        // well-compressed data and is therefore poorly predicted by the CPU.
        var symbol = rs.Code < bound ? 0u : 1u;
        mask = (uint)-(int)symbol; // 0 for symbol 0, 0xFFFFFFFF for symbol 1

        rs.Range = (bound & ~mask) | ((range - bound) & mask);
        rs.Code -= bound & mask;

        // UPDATE_0 (symbol 0) is `prob + ((K_BIT_MODEL_TOTAL - prob) >> 5)`; UPDATE_1
        // (symbol 1) is `prob - (prob >> 5)`. KBitModelOffsetFast (31) is the standard LZMA
        // bias that makes a single *arithmetic* (signed) shift reproduce UPDATE_1's
        // logical-shift result from a target of 0, so both formulas collapse into one
        // branchless expression selected by the same mask used above.
        int target = (int)(
            (RangeCoder.BitDecoder.K_BIT_MODEL_TOTAL & ~mask) | (uint)(KBitModelOffsetFast & mask)
        );
        *probSlot = (ushort)((int)prob + ((target - (int)prob) >> KNumMoveBitsFast));

        if (rs.Range < RangeCoder.Decoder.K_TOP_VALUE)
        {
            rs.Range <<= 8;
            rs.Code = (rs.Code << 8) | rs.ReadByte();
        }
        return symbol;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe uint DecodeBitFast(ref FastRangeState rs, ushort* probs, int index) =>
        DecodeBitFastCore(ref rs, probs + index, probs[index], out _);

    // Split form of DecodeBitFastCore used only for the outer dispatch bit (IsMatch): mirrors
    // the ASM's IF_BIT_x_NOUP / UPDATE_0 / UPDATE_1 split, where the probability-model update is
    // deferred past the (unavoidable, since literal vs. match are wholly different code) branch
    // so it can be interleaved with independent work in each arm instead of sitting on the
    // decode's own critical path.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint DecodeBitFastNoUpdate(ref FastRangeState rs, uint prob, out uint mask)
    {
        var range = rs.Range;
        var bound = (range >> RangeCoder.BitDecoder.K_NUM_BIT_MODEL_TOTAL_BITS) * prob;
        var symbol = rs.Code < bound ? 0u : 1u;
        mask = (uint)-(int)symbol;
        rs.Range = (bound & ~mask) | ((range - bound) & mask);
        rs.Code -= bound & mask;
        if (rs.Range < RangeCoder.Decoder.K_TOP_VALUE)
        {
            rs.Range <<= 8;
            rs.Code = (rs.Code << 8) | rs.ReadByte();
        }
        return symbol;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void UpdateProbFast(ushort* probSlot, uint prob, uint mask)
    {
        int target = (int)(
            (RangeCoder.BitDecoder.K_BIT_MODEL_TOTAL & ~mask) | (uint)(KBitModelOffsetFast & mask)
        );
        *probSlot = (ushort)((int)prob + ((target - (int)prob) >> KNumMoveBitsFast));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe uint BitTreeDecodeFast(
        ref FastRangeState rs,
        ushort* probs,
        int baseIndex,
        int numBits
    )
    {
        var p = probs + baseIndex;
        uint m = 1;
        // The very first probability must still be loaded fresh; from then on `prob` always
        // arrives pre-loaded from the previous level's prefetch below.
        var prob = (uint)p[1];
        for (var i = 0; i < numBits; i++)
        {
            var child0 = m << 1;
            // Prefetch BOTH possible next-level probabilities now: which child we'll actually
            // need depends on the bit we're about to decode, but the child *indices* only
            // depend on `m`, which is already known - so these loads can proceed in parallel
            // with (instead of only after) the branchless decode below, hiding their latency.
            var hasNext = i + 1 < numBits;
            uint probChild0 = 0,
                probChild1 = 0;
            if (hasNext)
            {
                probChild0 = p[child0];
                probChild1 = p[child0 + 1];
            }

            var bit = DecodeBitFastCore(ref rs, p + m, prob, out var mask);

            m = child0 + bit;
            if (hasNext)
            {
                prob = (probChild0 & ~mask) | (probChild1 & mask);
            }
        }
        return m - ((uint)1 << numBits);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe uint BitTreeReverseDecodeFast(
        ref FastRangeState rs,
        ushort* probs,
        int baseIndex,
        int numBits
    )
    {
        var p = probs + baseIndex;
        uint m = 1;
        var prob = (uint)p[1];
        uint symbol = 0;
        for (var i = 0; i < numBits; i++)
        {
            var child0 = m << 1;
            var hasNext = i + 1 < numBits;
            uint probChild0 = 0,
                probChild1 = 0;
            if (hasNext)
            {
                probChild0 = p[child0];
                probChild1 = p[child0 + 1];
            }

            var bit = DecodeBitFastCore(ref rs, p + m, prob, out var mask);
            symbol |= bit << i;

            m = child0 + bit;
            if (hasNext)
            {
                prob = (probChild0 & ~mask) | (probChild1 & mask);
            }
        }
        return symbol;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint DecodeDirectBitsFast(ref FastRangeState rs, int numTotalBits)
    {
        uint result = 0;
        for (var i = numTotalBits; i > 0; i--)
        {
            rs.Range >>= 1;
            var t = (rs.Code - rs.Range) >> 31;
            rs.Code -= rs.Range & (t - 1);
            result = (result << 1) | (1 - t);
            if (rs.Range < RangeCoder.Decoder.K_TOP_VALUE)
            {
                rs.Code = (rs.Code << 8) | rs.ReadByte();
                rs.Range <<= 8;
            }
        }
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe uint LenDecodeFast(ref FastRangeState rs, ushort* probs, uint posState)
    {
        if (DecodeBitFast(ref rs, probs, LenChoiceIndex) == 0)
        {
            return BitTreeDecodeFast(
                ref rs,
                probs,
                LenLowBase + (int)posState * LenLowStride,
                Base.K_NUM_LOW_LEN_BITS
            );
        }
        var symbol = Base.K_NUM_LOW_LEN_SYMBOLS;
        if (DecodeBitFast(ref rs, probs, LenChoice2Index) == 0)
        {
            symbol += BitTreeDecodeFast(
                ref rs,
                probs,
                LenMidBase + (int)posState * LenMidStride,
                Base.K_NUM_MID_LEN_BITS
            );
        }
        else
        {
            symbol += Base.K_NUM_MID_LEN_SYMBOLS;
            symbol += BitTreeDecodeFast(ref rs, probs, LenHighBase, Base.K_NUM_HIGH_LEN_BITS);
        }
        return symbol;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint GetFastLiteralBaseIndex(uint pos, byte prevByte) =>
        (
            ((pos & _fLiteralPosMask) << _fLiteralNumPrevBits)
            + (uint)(prevByte >> (8 - _fLiteralNumPrevBits))
        ) * 0x300;

    // baseP/firstProb (root of the literal tree, index 1) are precomputed by the caller -
    // pos/prevByte are already known before the IsMatch decode resolves, so hoisting this load
    // out lets it overlap with the IsMatch bit-decode instead of stalling right after it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe byte LiteralDecodeNormalFast(
        ref FastRangeState rs,
        ushort* baseP,
        uint firstProb
    )
    {
        var p = baseP;
        // Same one-level-ahead child-probability prefetch as BitTreeDecodeFast (see there),
        // applied to the hottest call site in the decoder: one 8-bit literal-tree decode per
        // literal byte. Manually unrolled (mirroring the ASM's explicit BIT_0/BIT_1x7
        // sequence, as opposed to a loop) because RyuJIT does not inline methods containing
        // a loop - leaving this as a `for` loop, even with AggressiveInlining, forces this
        // call to remain a real call boundary, which makes `rs` address-exposed and prevents
        // the JIT from keeping Range/Code in registers for the rest of the CodeFast loop.
        uint m = 1;
        var prob = firstProb;

        var child0 = m << 1;
        var probChild0 = p[child0];
        var probChild1 = p[child0 + 1];
        var bit = DecodeBitFastCore(ref rs, p + m, prob, out var mask);
        m = child0 + bit;
        prob = (probChild0 & ~mask) | (probChild1 & mask);

        child0 = m << 1;
        probChild0 = p[child0];
        probChild1 = p[child0 + 1];
        bit = DecodeBitFastCore(ref rs, p + m, prob, out mask);
        m = child0 + bit;
        prob = (probChild0 & ~mask) | (probChild1 & mask);

        child0 = m << 1;
        probChild0 = p[child0];
        probChild1 = p[child0 + 1];
        bit = DecodeBitFastCore(ref rs, p + m, prob, out mask);
        m = child0 + bit;
        prob = (probChild0 & ~mask) | (probChild1 & mask);

        child0 = m << 1;
        probChild0 = p[child0];
        probChild1 = p[child0 + 1];
        bit = DecodeBitFastCore(ref rs, p + m, prob, out mask);
        m = child0 + bit;
        prob = (probChild0 & ~mask) | (probChild1 & mask);

        child0 = m << 1;
        probChild0 = p[child0];
        probChild1 = p[child0 + 1];
        bit = DecodeBitFastCore(ref rs, p + m, prob, out mask);
        m = child0 + bit;
        prob = (probChild0 & ~mask) | (probChild1 & mask);

        child0 = m << 1;
        probChild0 = p[child0];
        probChild1 = p[child0 + 1];
        bit = DecodeBitFastCore(ref rs, p + m, prob, out mask);
        m = child0 + bit;
        prob = (probChild0 & ~mask) | (probChild1 & mask);

        child0 = m << 1;
        probChild0 = p[child0];
        probChild1 = p[child0 + 1];
        bit = DecodeBitFastCore(ref rs, p + m, prob, out mask);
        m = child0 + bit;
        prob = (probChild0 & ~mask) | (probChild1 & mask);

        child0 = m << 1;
        bit = DecodeBitFastCore(ref rs, p + m, prob, out mask);
        m = child0 + bit;

        return (byte)m;
    }

    // Shared plain-literal-tree tail used once a matched-literal decode diverges from
    // matchByte: from that point on there's no more matched-zone offset, so this is the same
    // decode as LiteralDecodeNormalFast's inner step, just resuming mid-tree from `symbol`.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe byte LiteralDecodeTailFast(ref FastRangeState rs, ushort* p, uint symbol)
    {
        while (symbol < 0x100)
        {
            var bit = DecodeBitFastCore(ref rs, p + symbol, p[symbol], out _);
            symbol = (symbol << 1) | bit;
        }
        return (byte)symbol;
    }

    // baseP/firstIndex/firstProb are precomputed by the caller for the same reason as in
    // LiteralDecodeNormalFast above (pos/prevByte/matchByte are all already known before the
    // IsMatch decode resolves).
    private static unsafe byte LiteralDecodeWithMatchByteFast(
        ref FastRangeState rs,
        ushort* baseP,
        byte matchByte,
        uint firstIndex,
        uint firstProb
    )
    {
        var p = baseP;

        // Same one-level-ahead prefetch as BitTreeDecodeFast, adapted for the matched-literal
        // zone: matchByte's bits are all known upfront (it comes from the dictionary, not from
        // decoding), so the *next* iteration's matched-zone index can be computed from it
        // immediately, independent of this iteration's decoded bit.
        uint symbol = 1;
        var matchBit = (uint)(matchByte >> 7) & 1;
        matchByte <<= 1;
        var index = (int)firstIndex;
        var prob = firstProb;

        for (var i = 0; i < 8; i++)
        {
            var nextMatchBit = (uint)(matchByte >> 7) & 1;
            matchByte <<= 1;
            var hasNext = i < 7;

            var child0 = (uint)((1 + nextMatchBit) << 8) + (symbol << 1);
            uint probChild0 = 0,
                probChild1 = 0;
            if (hasNext)
            {
                probChild0 = p[child0];
                probChild1 = p[child0 + 1];
            }

            var bit = DecodeBitFastCore(ref rs, p + index, prob, out var mask);
            symbol = (symbol << 1) | bit;

            if (matchBit != bit)
            {
                return LiteralDecodeTailFast(ref rs, p, symbol);
            }

            matchBit = nextMatchBit;
            if (hasNext)
            {
                index = (int)(child0 + bit);
                prob = (probChild0 & ~mask) | (probChild1 & mask);
            }
        }
        return (byte)symbol;
    }
}
#endif
