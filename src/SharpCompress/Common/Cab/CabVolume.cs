using System.IO;
using SharpCompress.Readers;

namespace SharpCompress.Common.Cab;

public class CabVolume : Volume
{
    internal CabVolume(Stream stream, ReaderOptions readerOptions)
        : base(stream, readerOptions) { }

    internal CabHeader? Header { get; set; }

    public override bool IsFirstVolume => Header?.IsFirstVolume ?? true;

    /// <summary>
    /// The cabinet belongs to a set of cabinets.
    /// </summary>
    public override bool IsMultiVolume => Header?.IsMultiVolume ?? false;
}
