namespace SharpCompress.Common;

// A reader may have to decompress the unread tail just to reach the next header.
// Only optional payload checks may be skipped during that drain.
internal interface IEntryChecksum
{
    void DisableCheck();
}
