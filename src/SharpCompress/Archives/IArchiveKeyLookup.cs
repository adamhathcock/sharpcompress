using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Archives;

/// <summary>
/// Tells whether adding an entry would be rejected because its key is already in the archive.
/// </summary>
internal interface IArchiveKeyLookup
{
    bool ContainsKey(string key);

    ValueTask<bool> ContainsKeyAsync(string key, CancellationToken cancellationToken);
}
