using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SharpCompress.Common;
using SharpCompress.Factories;

namespace SharpCompress.Archives;

internal abstract class ArchiveVolumeFactory
{
    internal static FileInfo? GetFilePart(int index, FileInfo part1) //base the name on the first part
    {
        FileInfo? item = null;

        //split 001, 002 ...
        var m = Regex.Match(part1.Name, @"^(.*\.)([0-9]+)$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            item = new FileInfo(
                Path.Combine(
                    part1.DirectoryName!,
                    String.Concat(
                        m.Groups[1].Value,
                        (index + 1)
                            .ToString(Constants.DefaultCultureInfo)
                            .PadLeft(m.Groups[2].Value.Length, '0')
                    )
                )
            );
        }

        return item is null ? null : ResolveFilePart(item);
    }

    internal static string GetBaseName(string fileName, ArchiveType type)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);

        //split 001, 002 ... the archive extension, if there is one, comes before the number
        if (
            Regex.IsMatch(fileName, @"\.[0-9]+$")
            && Factory
                .Factories.Where(x => x.KnownArchiveType == type)
                .SelectMany(x => x.GetSupportedExtensions())
                .Any(x => name.EndsWith("." + x, StringComparison.OrdinalIgnoreCase))
        )
        {
            name = Path.GetFileNameWithoutExtension(name);
        }

        //new style rar - .part1 | .part01 | .part001 ....
        return type == ArchiveType.Rar
            ? Regex.Replace(name, @"\.part[0-9]+$", string.Empty, RegexOptions.IgnoreCase)
            : name;
    }

    internal static FileInfo? ResolveFilePart(FileInfo item)
    {
        if (item.Exists)
        {
            return item;
        }
        if (!item.Directory!.Exists)
        {
            return null;
        }
        FileInfo? match = null;
        foreach (var file in item.Directory.EnumerateFiles())
        {
            if (!string.Equals(file.Name, item.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (match is not null)
            {
                throw new InvalidFormatException($"Ambiguous archive volume name: {item.Name}");
            }
            match = file;
        }
        return match;
    }
}
