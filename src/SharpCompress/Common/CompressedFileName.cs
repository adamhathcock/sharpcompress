using System;
using System.IO;
using SharpCompress.IO;

namespace SharpCompress.Common;

/// <summary>
/// Names the content of a compressed file that has no name stored in it.
/// </summary>
internal static class CompressedFileName
{
    private const string DefaultName = "data";

    /// <summary>
    /// Derives the name from the file that <paramref name="stream"/> reads, without the first of
    /// <paramref name="extensions"/> that it ends with.
    /// </summary>
    internal static string Derive(Stream stream, params string[] extensions)
    {
        // Unwrap only the wrappers around the source, not streams of an outer archive
        while (stream is SharpCompressStream or SourceStream)
        {
            stream = ((IStreamStack)stream).BaseStream();
        }

        if (stream is not FileStream fileStream || string.IsNullOrEmpty(fileStream.Name))
        {
            return DefaultName;
        }

        var fileName = Path.GetFileName(fileStream.Name);
        foreach (var extension in extensions)
        {
            if (fileName.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase))
            {
                var stem = fileName.Substring(0, fileName.Length - extension.Length - 1);
                return stem is "" or "." or ".." ? DefaultName : stem;
            }
        }

        // Extraction beside the source must not target the compressed file itself.
        return fileName.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)
            ? Path.ChangeExtension(fileName, ".tar")
            : fileName + ".out";
    }
}
