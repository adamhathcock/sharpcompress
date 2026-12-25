using System.IO;

namespace SharpCompress.Compressors.Filters;

internal class BCJFilterARM : Filter
{
    private int _pos;

    public BCJFilterARM(bool isEncoder, Stream baseStream)
        : base(isEncoder, baseStream, 4) => _pos = 8;

    protected override int Transform(System.Span<byte> buffer)
    {
        var end = buffer.Length - 4;
        int i;

        for (i = 0; i <= end; i += 4)
        {
            if ((buffer[i + 3] & 0xFF) == 0xEB)
            {
                var src =
                    ((buffer[i + 2] & 0xFF) << 16)
                    | ((buffer[i + 1] & 0xFF) << 8)
                    | (buffer[i] & 0xFF);

                src <<= 2;

                int dest;
                if (_isEncoder)
                {
                    dest = src + (_pos + i);
                }
                else
                {
                    dest = src - (_pos + i);
                }

                dest >>>= 2;
                buffer[i + 2] = (byte)(dest >>> 16);
                buffer[i + 1] = (byte)(dest >>> 8);
                buffer[i] = (byte)dest;
            }
        }

        _pos += i;
        return i;
    }
}
