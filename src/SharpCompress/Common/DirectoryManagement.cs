using System;
using System.IO;

namespace SharpCompress.Common;

internal static class DirectoryManagement
{
    internal const string CreateDirectoryOutsideDestinationMessage =
        "Entry is trying to create a directory outside of the destination directory.";
    internal const string WriteFileOutsideDestinationMessage =
        "Entry is trying to write a file outside of the destination directory.";
    internal const string LinkTargetOutsideDestinationMessage =
        "Entry is trying to create a symbolic link whose target is outside of the destination directory.";
    internal const string ReparsePointInDestinationMessage =
        "Entry is trying to extract through a symbolic link or reparse point.";

    internal static string GetFullDestinationDirectoryPath(string destinationDirectory)
    {
        var fullDestinationDirectoryPath = Path.GetFullPath(destinationDirectory);

        // Keep the trailing separator so prefix checks cannot match sibling directories.
        if (
            !IsDirectorySeparator(
                fullDestinationDirectoryPath[fullDestinationDirectoryPath.Length - 1]
            )
        )
        {
            fullDestinationDirectoryPath += Path.DirectorySeparatorChar;
        }

        if (!Directory.Exists(fullDestinationDirectoryPath))
        {
            throw new ExtractionException(
                $"Directory does not exist to extract to: {fullDestinationDirectoryPath}"
            );
        }

        return fullDestinationDirectoryPath;
    }

    internal static void EnsurePathInDestinationDirectory(
        string destinationPath,
        string fullDestinationDirectoryPath,
        string exceptionMessage
    )
    {
        if (destinationPath.StartsWith(fullDestinationDirectoryPath, Utility.PathComparison))
        {
            return;
        }

        if (
            string.Equals(
                destinationPath,
                TrimTrailingDirectorySeparators(fullDestinationDirectoryPath),
                Utility.PathComparison
            )
        )
        {
            return;
        }

        throw new ExtractionException(exceptionMessage);
    }

    // Count only the normalized, contained path before any per-component filesystem checks.
    internal static void EnsureDirectoryDepth(
        string directory,
        string fullDestinationDirectoryPath,
        bool includeLeaf,
        int? maxDirectoryDepth
    )
    {
        if (maxDirectoryDepth is not int limit)
        {
            return;
        }
        if (limit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDirectoryDepth));
        }

        var depth = includeLeaf ? 1 : 0;
        if (directory.Length > fullDestinationDirectoryPath.Length)
        {
            var remaining = directory.AsSpan(fullDestinationDirectoryPath.Length);
            while (depth <= limit && TryReadPathComponent(ref remaining, out _))
            {
                depth++;
            }
        }
        if (depth > limit)
        {
            throw new ExtractionException(
                $"The entry exceeds the {nameof(ExtractionOptions.MaxDirectoryDepth)} limit of {limit}."
            );
        }
    }

    internal static void EnsureNoReparsePointInDestinationDirectory(
        string destinationPath,
        string fullDestinationDirectoryPath
    )
    {
        var destinationDirectoryPath = TrimTrailingDirectorySeparators(
            fullDestinationDirectoryPath
        );
        EnsurePathIsNotReparsePoint(destinationDirectoryPath);

        if (string.Equals(destinationPath, destinationDirectoryPath, Utility.PathComparison))
        {
            return;
        }

        var remaining = destinationPath.AsSpan(fullDestinationDirectoryPath.Length);
        var path = destinationDirectoryPath;

        while (TryReadPathComponent(ref remaining, out var pathPart))
        {
            path = Path.Combine(path, pathPart.ToString());

            if (!PathExistsAndIsNotReparsePoint(path))
            {
                return;
            }
        }
    }

    internal static void CreateDirectory(
        string destinationPath,
        string fullDestinationDirectoryPath
    )
    {
        EnsureNoReparsePointInDestinationDirectory(destinationPath, fullDestinationDirectoryPath);

        if (!Directory.Exists(destinationPath))
        {
            Directory.CreateDirectory(destinationPath);
        }

        EnsureNoReparsePointInDestinationDirectory(destinationPath, fullDestinationDirectoryPath);
    }

    internal static void EnsureLinkTargetInDestinationDirectory(
        string destinationFileName,
        string linkTarget,
        string fullDestinationDirectoryPath
    )
    {
        // GetFullPath collapses ".." before the filesystem follows links. A named component
        // could be a link created even later in the archive, so only allow leading "..".
        var seenNamedComponent = false;
        var remaining = linkTarget.AsSpan();
        while (TryReadPathComponent(ref remaining, out var part))
        {
            if (part.SequenceEqual("..".AsSpan()))
            {
                if (seenNamedComponent)
                {
                    throw new ExtractionException(
                        "Entry is trying to create a symbolic link whose target contains '..' after a named path component."
                    );
                }
            }
            else if (!part.SequenceEqual(".".AsSpan()))
            {
                seenNamedComponent = true;
            }
        }

        var destinationDirectory = Path.GetDirectoryName(destinationFileName)
            .NotNull("Destination directory is null");
        var fullLinkTargetPath = Path.GetFullPath(Path.Combine(destinationDirectory, linkTarget));

        EnsurePathInDestinationDirectory(
            fullLinkTargetPath,
            fullDestinationDirectoryPath,
            LinkTargetOutsideDestinationMessage
        );
    }

    internal static void EnsurePathIsNotReparsePoint(string path)
    {
        var destinationDirectory = Path.GetDirectoryName(path);
        if (destinationDirectory is not null)
        {
            PathExistsAndIsNotReparsePoint(destinationDirectory);
        }
        PathExistsAndIsNotReparsePoint(path);
    }

    private static bool PathExistsAndIsNotReparsePoint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new ExtractionException(ReparsePointInDestinationMessage);
            }

            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new ExtractionException(
                "Unable to verify the extraction path for symbolic links or reparse points.",
                exception
            );
        }
        catch (IOException exception)
        {
            throw new ExtractionException(
                "Unable to verify the extraction path for symbolic links or reparse points.",
                exception
            );
        }
    }

    private static bool TryReadPathComponent(
        ref ReadOnlySpan<char> path,
        out ReadOnlySpan<char> part
    )
    {
        while (!path.IsEmpty && IsDirectorySeparator(path[0]))
        {
            path = path.Slice(1);
        }
        var end = path.IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        part = end < 0 ? path : path.Slice(0, end);
        path = end < 0 ? default : path.Slice(end + 1);
        return !part.IsEmpty;
    }

    private static bool IsDirectorySeparator(char value) =>
        value == Path.DirectorySeparatorChar || value == Path.AltDirectorySeparatorChar;

    private static string TrimTrailingDirectorySeparators(string path)
    {
        var root = Path.GetPathRoot(path);
        var rootLength = root?.Length ?? 0;
        var end = path.Length;

        while (end > rootLength && IsDirectorySeparator(path[end - 1]))
        {
            end--;
        }

        return end == path.Length ? path : path.Substring(0, end);
    }
}
