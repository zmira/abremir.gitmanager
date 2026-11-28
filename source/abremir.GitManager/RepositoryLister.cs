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

        Parallel.ForEach(
            GetCandidateSubdirectories(baseFolder),
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            directory => ScanDirectory(directory, repositories, depth: 0));

        return [.. repositories];
    }

    private static void ScanDirectory(string folder, ConcurrentBag<Repository> repositories, int depth)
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

        // Parallelize shallow levels so nested folder hierarchies still utilize all cores.
        if (depth < 2)
        {
            Parallel.ForEach(
                GetCandidateSubdirectories(folder),
                new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                subdirectory => ScanDirectory(subdirectory, repositories, depth + 1));
        }
        else
        {
            foreach (var subdirectory in GetCandidateSubdirectories(folder))
            {
                ScanDirectory(subdirectory, repositories, depth + 1);
            }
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

        Repository candidate;
        try
        {
            candidate = new Repository(folder);
        }
        catch (RepositoryNotFoundException)
        {
            return false;
        }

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
