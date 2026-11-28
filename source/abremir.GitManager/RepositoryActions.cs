using System.Collections.Concurrent;
using System.Diagnostics;
using abremir.GitManager.Models;
using LibGit2Sharp;

namespace abremir.GitManager;

internal static class RepositoryActions
{
    // Lazy<T> with ExecutionAndPublication ensures concurrent tasks for the same host invoke `git credential fill` only once.
    private static readonly ConcurrentDictionary<string, Lazy<(string? Username, string? Password)>> _credentials = new(StringComparer.OrdinalIgnoreCase);

    internal static void Fetch(Repository repository)
    {
        var remote = GetRemote(repository);
        var refSpecs = remote.FetchRefSpecs.Select(x => x.Specification);

        Commands.Fetch(repository, remote.Name, refSpecs, GetFetchOptions(), null);
    }

    internal static void Pull(Repository repository) =>
        Commands.Pull(repository, repository.Config.BuildSignature(DateTimeOffset.Now), new PullOptions { FetchOptions = GetFetchOptions() });

    internal static RepositoryStatus RetrieveStatus(Repository repository) =>
        repository.RetrieveStatus();

    internal static void Reset(Repository repository, Commit commit) =>
        repository.Reset(ResetMode.Hard, commit);

    internal static List<ChangedItem> GetChanges(Repository repository)
    {
        using var repositoryPatch = repository.Diff.Compare<Patch>(repository.Head.Tip.Tree, DiffTargets.Index | DiffTargets.WorkingDirectory);

        List<ChangedItem> changedItems = [];

        foreach (var patchEntry in repositoryPatch)
        {
            changedItems.Add(new(patchEntry.Path, patchEntry.Status, patchEntry.Patch));
        }

        return changedItems;
    }

    private static Remote GetRemote(Repository repository)
    {
        var remoteName = repository.Head.RemoteName;
        var remote = (!string.IsNullOrEmpty(remoteName) ? repository.Network.Remotes[remoteName] : null)
            ?? repository.Network.Remotes["origin"]
            ?? repository.Network.Remotes.FirstOrDefault();

        return remote ?? throw new InvalidOperationException("No remote configured for repository.");
    }

    private static FetchOptions GetFetchOptions()
    {
        static Credentials CredentialsProvider(string url, string _, SupportedCredentialTypes __)
        {
            var (username, password) = GetCredentials(url);

            return new UsernamePasswordCredentials
            {
                Username = username,
                Password = password
            };
        }

        return new FetchOptions { CredentialsProvider = CredentialsProvider, Prune = true, TagFetchMode = TagFetchMode.Auto };
    }

    private static (string? Username, string? Password) GetCredentials(string url)
    {
        var uri = new Uri(url);

        var lazyCredentials = _credentials.GetOrAdd(
            uri.Host,
            _ => new Lazy<(string? Username, string? Password)>(
                () => FetchCredentialsFromGit(uri),
                LazyThreadSafetyMode.ExecutionAndPublication));

        return lazyCredentials.Value;
    }

    private static (string? Username, string? Password) FetchCredentialsFromGit(Uri uri)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            Arguments = "credential fill",
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };

        using var process = new Process
        {
            StartInfo = startInfo
        };

        process.Start();

        // Write query to stdin.
        // For stdin to work we need to send \n instead of WriteLine
        // We need to send empty line at the end
        process.StandardInput.NewLine = "\n";
        process.StandardInput.WriteLine($"protocol={uri.Scheme}");
        process.StandardInput.WriteLine($"host={uri.Host}");
        process.StandardInput.WriteLine($"path={uri.AbsolutePath}");
        process.StandardInput.WriteLine();
        process.StandardInput.Close();

        // Get user/pass from stdout
        string? username = null;
        string? password = null;
        string? line;
        while ((line = process.StandardOutput.ReadLine()) is not null)
        {
            if (line.StartsWith("username=", StringComparison.OrdinalIgnoreCase))
            {
                username = line[(line.IndexOf('=') + 1)..];
            }
            else if (line.StartsWith("password=", StringComparison.OrdinalIgnoreCase))
            {
                password = line[(line.IndexOf('=') + 1)..];
            }
        }

        process.WaitForExit();

        return (username, password);
    }
}
