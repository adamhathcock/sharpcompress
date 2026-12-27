using System;
using System.IO;
using SharpCompress.Common;
using SharpCompress.Compressors.Filters;

namespace SharpCompress.Compressors.Xz.Filters;

public partial class Arm64Filter : BlockFilter
{
    public override bool AllowAsLast => false;

    public override bool AllowAsNonLast => true;

    public override bool ChangesDataSize => false;

    public override void Init(byte[] properties)
    {
        if (properties.Length != 0 && properties.Length != 4)
        {
            throw new InvalidFormatException("ARM64 properties unexpected length");
        }

        if (properties.Length == 4)
        {
            throw new InvalidFormatException("ARM64 properties offset is not supported");
        }
    }

    public override void ValidateFilter() { }

    public override void SetBaseStream(Stream stream) =>
        SetOwnedStream(
            new BcjFilterStream(stream, (buffer, count, ip) =>
                BCJFilterARM64.Convert(buffer.AsSpan(0, count), ip, false)
            )
        );
}
