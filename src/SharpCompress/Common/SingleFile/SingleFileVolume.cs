using System.IO;
using SharpCompress.Readers;

namespace SharpCompress.Common.SingleFile;

internal sealed class SingleFileVolume(Stream stream, ReaderOptions options)
    : Volume(stream, options)
{
    public override bool IsMultiVolume => false;
}
