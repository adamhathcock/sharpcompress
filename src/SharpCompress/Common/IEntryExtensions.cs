using System;
using System.IO;
using SharpCompress.Services;

namespace SharpCompress.Common;

internal static partial class IEntryExtensions
{
    internal static Stream WrapWithChecksumValidation(
        IEntry entry,
        Stream source,
        ExtractionOptions? options
    )
    {
        options ??= new ExtractionOptions();
        if (!options.CheckCrc)
        {
            // A 7z stream can already be checking the CRC before extraction starts.
            if (source is EntryStream readerStream)
            {
                readerStream.DisableCrcCheck();
            }
            else if (source is SevenZip.SevenZipCrcStream archiveStream)
            {
                archiveStream.DisableCheck();
            }
            return source;
        }
        if (entry is Entry typedEntry)
        {
            return typedEntry.WrapWithChecksumValidation(source, options);
        }

        return source;
    }

    extension(IEntry entry)
    {
        /// <summary>
        /// Extract to specific directory, retaining filename
        /// </summary>
        internal void WriteEntryToDirectory(
            string destinationDirectory,
            ExtractionOptions? options,
            Action<string> write
        )
        {
            options ??= new ExtractionOptions();
            var fullDestinationDirectoryPath = DirectoryManagement.GetFullDestinationDirectoryPath(
                destinationDirectory
            );

            WriteEntryToDirectoryCore(entry, fullDestinationDirectoryPath, options, write);
        }

        internal void WriteEntryToDirectoryCore(
            string fullDestinationDirectoryPath,
            ExtractionOptions options,
            Action<string>? write
        )
        {
            if (entry.LinkTarget is not null && options.SymbolicLinkHandler is null)
            {
                return;
            }

            var destinationFileName = GetEntryDestinationFileName(
                entry,
                fullDestinationDirectoryPath,
                options
            );

            if (!entry.IsDirectory)
            {
                destinationFileName = Path.GetFullPath(destinationFileName);

                DirectoryManagement.EnsurePathInDestinationDirectory(
                    destinationFileName,
                    fullDestinationDirectoryPath,
                    DirectoryManagement.WriteFileOutsideDestinationMessage
                );

                DirectoryManagement.EnsureNoReparsePointInDestinationDirectory(
                    destinationFileName,
                    fullDestinationDirectoryPath
                );

                if (entry.LinkTarget is not null)
                {
                    DirectoryManagement.EnsureLinkTargetInDestinationDirectory(
                        destinationFileName,
                        entry.LinkTarget,
                        fullDestinationDirectoryPath
                    );
                }

                write?.Invoke(destinationFileName);
            }
            else if (options.ExtractFullPath)
            {
                destinationFileName = Path.GetFullPath(destinationFileName);

                DirectoryManagement.EnsurePathInDestinationDirectory(
                    destinationFileName,
                    fullDestinationDirectoryPath,
                    DirectoryManagement.CreateDirectoryOutsideDestinationMessage
                );

                DirectoryManagement.CreateDirectory(
                    destinationFileName,
                    fullDestinationDirectoryPath
                );
            }
        }

        private string GetEntryDestinationFileName(
            string fullDestinationDirectoryPath,
            ExtractionOptions options
        )
        {
            var file = Path.GetFileName(entry.Key.NotNull("Entry Key is null"))
                .NotNull("File is null");
            file = Utility.ReplaceInvalidFileNameChars(file);

            if (options.ExtractFullPath)
            {
                var folder = Path.GetDirectoryName(entry.Key.NotNull("Entry Key is null"))
                    .NotNull("Directory is null");
                folder = Utility.ReplaceInvalidDirectoryNameChars(folder);
                var destdir = Path.GetFullPath(Path.Combine(fullDestinationDirectoryPath, folder));

                DirectoryManagement.EnsurePathInDestinationDirectory(
                    destdir,
                    fullDestinationDirectoryPath,
                    entry.IsDirectory
                        ? DirectoryManagement.CreateDirectoryOutsideDestinationMessage
                        : DirectoryManagement.WriteFileOutsideDestinationMessage
                );

                // Directory entries can have a final name or end in a separator.
                DirectoryManagement.EnsureDirectoryDepth(
                    destdir,
                    fullDestinationDirectoryPath,
                    entry.IsDirectory && file is not ("" or "." or ".."),
                    options.MaxDirectoryDepth
                );
                DirectoryManagement.CreateDirectory(destdir, fullDestinationDirectoryPath);

                return Path.Combine(destdir, file);
            }

            return Path.Combine(fullDestinationDirectoryPath, file);
        }

        public void WriteEntryToFile(
            string destinationFileName,
            ExtractionOptions? options,
            Action<string, FileMode> openAndWrite
        )
        {
            options ??= new ExtractionOptions();
            if (entry.LinkTarget != null)
            {
                options.SymbolicLinkHandler?.Invoke(destinationFileName, entry.LinkTarget);
            }
            else
            {
                DirectoryManagement.EnsurePathIsNotReparsePoint(destinationFileName);

                var fm = FileMode.Create;

                if (!options.Overwrite)
                {
                    fm = FileMode.CreateNew;
                }

                openAndWrite(destinationFileName, fm);
                entry.PreserveExtractionOptions(destinationFileName, options);
            }
        }

        internal void PreserveExtractionOptions(
            string destinationFileName,
            ExtractionOptions options
        )
        {
            if (options.PreserveFileTime || options.PreserveAttributes)
            {
                var nf = new FileInfo(destinationFileName);
                if (!nf.Exists)
                {
                    return;
                }

                // FileInfo's local setters use the host zone, which can differ from the archive clock.
                if (options.PreserveFileTime)
                {
                    var clock = LibraryDefaults.Time;
                    if (entry.CreatedTime.HasValue)
                    {
                        try
                        {
                            nf.CreationTimeUtc = clock.ToUniversalTime(entry.CreatedTime.Value);
                        }
                        catch
                        {
                            // Invalid time or the OS rejected
                        }
                    }

                    if (entry.LastModifiedTime.HasValue)
                    {
                        try
                        {
                            nf.LastWriteTimeUtc = clock.ToUniversalTime(
                                entry.LastModifiedTime.Value
                            );
                        }
                        catch
                        {
                            // Invalid time or the OS rejected
                        }
                    }

                    if (entry.LastAccessedTime.HasValue)
                    {
                        try
                        {
                            nf.LastAccessTimeUtc = clock.ToUniversalTime(
                                entry.LastAccessedTime.Value
                            );
                        }
                        catch
                        {
                            // Invalid time or the OS rejected
                        }
                    }
                }

                if (options.PreserveAttributes)
                {
                    var attributes = entry is Entry typed ? typed.WindowsAttributes : entry.Attrib;
                    if (attributes.HasValue)
                    {
                        nf.Attributes = (FileAttributes)
                            Enum.ToObject(typeof(FileAttributes), attributes.Value);
                    }
                }
            }
        }
    }
}
