namespace SharpCompress.IO;

/// <summary>
/// An entry stream that can encounter an unrecoverable error, after which
/// disposal must not attempt to drain the remaining entry data.
/// </summary>
internal interface IFaultableStream
{
    bool IsFaulted { get; }
}
