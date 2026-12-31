using System.IO;

namespace SharpCompress.Common;

/// <summary>Controls the file streams SharpCompress opens from paths and FileInfo instances.</summary>
public sealed record FileOpenOptions
{
    /// <summary>Use Open for reading and Create, CreateNew or Truncate for writing.
    /// Extraction uses ExtractionOptions.Overwrite instead.</summary>
    public FileMode Mode { get; set; } = FileMode.Open;

    /// <summary>Access required on the file.</summary>
    public FileAccess Access { get; set; } = FileAccess.Read;

    /// <summary>Access allowed to other file handles.</summary>
    public FileShare Share { get; set; } = FileShare.Read;

    /// <summary>File flags. Async APIs also enable Asynchronous.</summary>
    public FileOptions Options { get; set; }

    /// <summary>FileStream buffer size in bytes, independent of archive copy buffers.</summary>
    public int BufferSize { get; set; } = 4096;

    /// <summary>Open an existing file for reading, allowing other readers.</summary>
    public static FileOpenOptions ForReading => new();

    /// <summary>Create or replace a file with exclusive write access.</summary>
    public static FileOpenOptions ForWriting =>
        new()
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
}
