using System;
using System.IO;

namespace SharpCompress.Compressors.Filters;

internal class BCJFilter : Filter
{
    private uint _pos;
    private uint _prevMask;

    public BCJFilter(bool isEncoder, Stream baseStream)
        : base(isEncoder, baseStream, 5) { }

    protected override int Transform(Span<byte> buffer, int offset, int count)
    {
        var processed = BranchExecFilter.ConvertX86(
            buffer.Slice(offset, count),
            _pos,
            ref _prevMask,
            _isEncoder
        );
        _pos += (uint)processed;
        return processed;
    }
}
