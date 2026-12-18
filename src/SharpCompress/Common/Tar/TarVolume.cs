using System.IO;
using SharpCompress.Readers;

namespace SharpCompress.Common.Tar;

public class TarVolume : Volume
{
    public TarVolume(Stream stream, ReaderOptions readerOptions, int index = 0)
        : base(stream, readerOptions, index) { }

    internal TarVolume(Stream stream, ReaderOptions readerOptions, bool rewind)
        : base(stream, readerOptions, rewind: rewind) { }
}
