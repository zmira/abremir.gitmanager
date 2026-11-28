using System.Collections.Concurrent;
using System.Collections.Frozen;
using LibGit2Sharp;

namespace abremir.GitManager;

internal static class RepositoryLister
{
    // Skip common dependency, build, and cache folders to avoid unnecessary directory traversal.
    private static readonly FrozenSet<string> ExcludedDirectories = FrozenSet.ToFrozenSet(
        ["node_modules", "bin", "obj", "packages", "target", "dist", "build", "out", "vendor", "__pycache__"],
        StringComparer.OrdinalIgnoreCase);

    // Skip reparse points (symlinks/junctions) to prevent cycles and redundant scans.
    private static readonly EnumerationOptions DirectoryEnumerationOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    internal static List<Repository> ListRepos(string baseFolder)
    {
        if (!Directory.Exists(baseFolder))
        {
            return [];
        }

        if (TryOpenValidRepository(baseFolder, out var rootRepository))
        {
            return [rootRepository!];
        }

        ConcurrentBag<Repository> repositories = [];

        var topLevelDirectories = GetCandidateSubdirectories(baseFolder);
        Parallel.ForEach(
            topLevelDirectories,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            directory => ScanDirectory(directory, repositories));

        return [.. repositories];
    }

    private static void ScanDirectory(string folder, ConcurrentBag<Repository> repositories)
    {
        var gitMarker = Path.Combine(folder, ".git");
        if (Directory.Exists(gitMarker) || File.Exists(gitMarker))
        {
            if (TryOpenValidRepository(folder, out var repository))
            {
                repositories.Add(repository!);
            }

            return;
        }

        foreach (var subdirectory in GetCandidateSubdirectories(folder))
        {
            ScanDirectory(subdirectory, repositories);
        }
    }

    private static IEnumerable<string> GetCandidateSubdirectories(string folder)
    {
        try
        {
            return Directory.EnumerateDirectories(folder, "*", DirectoryEnumerationOptions)
                .Where(directory =>
                {
                    var name = Path.GetFileName(directory);
                    return !string.IsNullOrEmpty(name)
                        && !name.StartsWith('.')
                        && !ExcludedDirectories.Contains(name);
                });
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    private static bool TryOpenValidRepository(string folder, out Repository? repository)
    {
        repository = null;

        if (!Repository.IsValid(folder))
        {
            return false;
        }

        var candidate = new Repository(folder);

        if (candidate.Info.IsBare
            || candidate.Info.IsHeadUnborn
            || candidate.Info.IsHeadDetached
            || candidate.Head.IsRemote
            || !candidate.Head.IsTracking)
        {
            candidate.Dispose();
            return false;
        }

        repository = candidate;
        return true;
    }
}
