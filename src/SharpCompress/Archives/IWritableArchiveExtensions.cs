using System;
using System.IO;
using SharpCompress.Common.Options;
using SharpCompress.Services;

namespace SharpCompress.Archives;

public static class IWritableArchiveExtensions
{
    extension(IWritableArchive writableArchive)
    {
        /// <summary>
        /// Adds every matching file below <paramref name="directoryPath"/>, plus an entry for each
        /// matching directory that is empty on disk. GZip archives cannot hold directories, so
        /// empty directories are skipped for them.
        /// </summary>
        public void AddAllFromDirectory(
            string directoryPath,
            string searchPattern = "*.*",
            SearchOption searchOption = SearchOption.AllDirectories
        ) =>
            LibraryDefaults.ArchiveFiles.AddAllFromDirectory(
                writableArchive,
                directoryPath,
                searchPattern,
                searchOption
            );

        public IArchiveEntry AddEntry(string key, string file) =>
            writableArchive.AddEntry(key, new FileInfo(file));

        public IArchiveEntry AddEntry(
            string key,
            Stream source,
            long size = 0,
            DateTime? modified = null
        ) => writableArchive.AddEntry(key, source, false, size, modified);

        public IArchiveEntry AddEntry(string key, FileInfo fileInfo) =>
            LibraryDefaults.ArchiveFiles.AddEntry(writableArchive, key, fileInfo);
    }

    public static void SaveTo<TOptions>(
        this IWritableArchive<TOptions> writableArchive,
        string filePath,
        TOptions options
    )
        where TOptions : IWriterOptions => writableArchive.SaveTo(new FileInfo(filePath), options);

    public static void SaveTo<TOptions>(
        this IWritableArchive<TOptions> writableArchive,
        FileInfo fileInfo,
        TOptions options
    )
        where TOptions : IWriterOptions =>
        LibraryDefaults.ArchiveFiles.SaveTo(writableArchive, fileInfo, options);
}
