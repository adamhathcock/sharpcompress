using System.Text;

namespace SharpCompress.Common.Rar.Headers;

/// <summary>
/// This is for the crazy Rar encoding that I don't understand
/// </summary>
internal static class FileNameDecoder
{
    internal static int GetChar(byte[] name, int pos) => name[pos] & 0xff;

    internal static string Decode(byte[] name, int encPos)
    {
        var decPos = 0;
        var flags = 0;
        var flagBits = 0;

        var low = 0;
        var high = 0;
        // The bounds checks follow unrar's EncodeFileName::Decode: a truncated name ends early.
        var highByte = encPos < name.Length ? GetChar(name, encPos++) : 0;
        var buf = new StringBuilder();
        while (encPos < name.Length)
        {
            if (flagBits == 0)
            {
                flags = GetChar(name, encPos++);
                flagBits = 8;
            }
            switch (flags >> 6)
            {
                case 0:
                    if (encPos >= name.Length)
                    {
                        break;
                    }
                    buf.Append((char)(GetChar(name, encPos++)));
                    ++decPos;
                    break;

                case 1:
                    if (encPos >= name.Length)
                    {
                        break;
                    }
                    buf.Append((char)(GetChar(name, encPos++) + (highByte << 8)));
                    ++decPos;
                    break;

                case 2:
                    if (encPos + 1 >= name.Length)
                    {
                        break;
                    }
                    low = GetChar(name, encPos);
                    high = GetChar(name, encPos + 1);
                    buf.Append((char)((high << 8) + low));
                    ++decPos;
                    encPos += 2;
                    break;

                case 3:
                    if (encPos >= name.Length)
                    {
                        break;
                    }
                    var length = GetChar(name, encPos++);
                    if ((length & 0x80) != 0)
                    {
                        if (encPos >= name.Length)
                        {
                            break;
                        }
                        var correction = GetChar(name, encPos++);
                        for (
                            length = (length & 0x7f) + 2;
                            length > 0 && decPos < name.Length;
                            length--, decPos++
                        )
                        {
                            low = (GetChar(name, decPos) + correction) & 0xff;
                            buf.Append((char)((highByte << 8) + low));
                        }
                    }
                    else
                    {
                        for (length += 2; length > 0 && decPos < name.Length; length--, decPos++)
                        {
                            buf.Append((char)(GetChar(name, decPos)));
                        }
                    }
                    break;
            }
            flags = (flags << 2) & 0xff;
            flagBits -= 2;
        }
        return buf.ToString();
    }
}
