using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpCompress.Common;
#if NET8_0_OR_GREATER
using System.IO.Enumeration;
#endif

namespace SharpCompress.Services;

/// <summary>
/// Lists files first, followed by matching directories that are empty on disk.
/// </summary>
internal sealed class SourceTree(
    ArchiveType archiveType,
    string directory,
    string searchPattern,
    SearchOption searchOption
)
{
#if NET8_0_OR_GREATER
    private readonly List<string>? _empty =
        archiveType != ArchiveType.GZip
        && searchOption == SearchOption.AllDirectories
        && searchPattern is "*" or "*.*"
            ? new()
            : null;

    // The recursive enumerator already visits each directory. Record only empty ones
    // as it finishes them, without opening any directory a second time.
    private sealed class TreeEnumerator : FileSystemEnumerator<string>
    {
        private readonly string _root;
        private readonly int _rootLength;
        private readonly List<string> _empty;
        private bool _hasChildren;

        internal TreeEnumerator(string root, List<string> empty)
            : base(
                root,
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = 0,
                    IgnoreInaccessible = false,
                }
            )
        {
            _root = root;
            var fullRoot = Path.GetFullPath(root);
            _rootLength = fullRoot.Length + (Path.EndsInDirectorySeparator(fullRoot) ? 0 : 1);
            _empty = empty;
        }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
        {
            _hasChildren = true;
            return !entry.IsDirectory;
        }

        protected override string TransformEntry(ref FileSystemEntry entry) =>
            entry.ToSpecifiedFullPath();

        protected override void OnDirectoryFinished(ReadOnlySpan<char> path)
        {
            if (!_hasChildren && path.Length > _rootLength)
            {
                _empty.Add(Path.Join(_root, path[_rootLength..]));
            }
            _hasChildren = false;
        }
    }
#endif

    internal IEnumerable<string> Files()
    {
#if NET8_0_OR_GREATER
        if (_empty is not null)
        {
            using var files = new TreeEnumerator(directory, _empty);
            while (files.MoveNext())
            {
                yield return files.Current;
            }
            yield break;
        }
#endif
        foreach (var file in Directory.EnumerateFiles(directory, searchPattern, searchOption))
        {
            yield return file;
        }
    }

    internal IEnumerable<string> EmptyDirectories()
    {
        // GZip holds a single file and rejects directory entries.
        if (archiveType == ArchiveType.GZip)
        {
            return [];
        }
#if NET8_0_OR_GREATER
        if (_empty is not null)
        {
            return _empty;
        }
#endif
        // A filtered search can miss children, and a top-level search never visits them.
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
