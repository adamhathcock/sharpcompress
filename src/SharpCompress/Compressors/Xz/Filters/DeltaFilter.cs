using System.IO;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Xz.Filters;

public partial class DeltaFilter : BlockFilter
{
    public override bool AllowAsLast => false;

    public override bool AllowAsNonLast => true;

    public override bool ChangesDataSize => false;

    private int _distance = 1;

    public override void Init(byte[] properties)
    {
        if (properties.Length != 1)
        {
            throw new InvalidFormatException("Delta properties unexpected length");
        }

        // The property is stored as distance - 1.
        _distance = properties[0] + 1;
    }

    public override void ValidateFilter() { }

    public override void SetBaseStream(Stream stream)
    {
        // The last decoded bytes, kept between the calls of BcjFilterStream.
        var history = new byte[_distance];
        var index = 0;
        SetOwnedStream(new BcjFilterStream(stream, (buffer, count, _) =>
            {
                for (var i = 0; i < count; i++)
                {
                    history[index] = buffer[i] += history[index];
                    index = index + 1 == history.Length ? 0 : index + 1;
                }
                return count;
            }));
    }
}
