using System;
using System.IO;

namespace SharpCompress.Performance.Benchmarks;

public abstract class ArchiveBenchmarkBase
{
    private static readonly string TestArchivesPath = FindTestArchivesPath();

    private static string FindTestArchivesPath()
    {
        // BenchmarkDotNet may run from a generated subdirectory, and a worktree
        // name can itself contain "SharpCompress.Performance".
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent
        )
        {
            var fixtures = Path.Combine(directory.FullName, "TestArchives", "Archives");
            if (Directory.Exists(fixtures))
            {
                return fixtures;
            }
        }

        throw new InvalidOperationException(
            $"TestArchives/Archives was not found above {AppContext.BaseDirectory}."
        );
    }

    protected static string GetArchivePath(string fileName) =>
        Path.Combine(TestArchivesPath, fileName);
}
