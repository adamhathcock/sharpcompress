using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpCompress.Common;

namespace SharpCompress.Services;

/// <summary>
/// Finds the directories that a file-only listing of a source tree would lose.
/// </summary>
internal static class EmptyDirectories
{
    /// <summary>
    /// Lists the directories below <paramref name="directory"/> that match the search and are empty
    /// on disk. Directories with content are left out, even if the search matches none of it.
    /// </summary>
    internal static IEnumerable<string> Enumerate(
        ArchiveType archiveType,
        string directory,
        string searchPattern,
        SearchOption searchOption
    )
    {
        // GZip holds a single file and rejects directory entries.
        if (archiveType == ArchiveType.GZip)
        {
            return [];
        }
        return Directory
            .EnumerateDirectories(directory, searchPattern, searchOption)
            .Where(IsEmpty);
    }

    private static bool IsEmpty(string directory)
    {
        try
        {
            return !Directory.EnumerateFileSystemEntries(directory).Any();
        }
        // A top-level-only search never opened subdirectories before, so one that is unreadable,
        // a dangling link, a dead mount or just deleted must not fail it. It isn't known to be
        // empty: omit it.
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
