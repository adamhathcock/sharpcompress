using SharpCompress.IO;

namespace SharpCompress.Compressors.Rar;

internal abstract class MultiVolumeReadOnlyStreamBase : AsyncDisposableStream
{
    public byte[]? CurrentCrc { get; protected set; }
    internal abstract bool PartConsumed { get; }
}
