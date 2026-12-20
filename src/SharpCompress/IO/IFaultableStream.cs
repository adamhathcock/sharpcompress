namespace SharpCompress.IO;

/// <summary>
/// An entry stream that can encounter an unrecoverable error, after which
/// disposal must not attempt to drain the remaining entry data.
/// </summary>
internal interface IFaultableStream
{
    bool IsFaulted { get; }
}

/// <summary>
/// The entry failed validation after consuming its last packed byte. An independent
/// next entry can still be read, but a solid decoder may depend on the damaged data.
/// </summary>
internal interface IEntryBoundary
{
    bool AtEntryBoundary { get; }
}
