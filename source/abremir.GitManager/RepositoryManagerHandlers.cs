using System.Diagnostics;
using abremir.GitManager.Models;
using Terminal.Gui.Views;

namespace abremir.GitManager;

internal partial class RepositoryManager
{
    // Cap concurrent network operations to avoid saturating connections or thread-pool workers.
    private static readonly int NetworkMaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8);

    private async Task<int> LoadRepositoriesHandler(string path, ProgressTracker progress)
    {
        progress.ReportProgress(0.25f);

        _repositoryTree.SelectedObject = null;
        _repositoryTree.ClearObjects();
        DisposeOriginalNodes();

        LogInfo($"Load all repositories from {path} - Started");

        progress.ReportProgress(0.5f);

        var startTimestamp = Stopwatch.GetTimestamp();

        var repos = await Task.Run(() => RepositoryLister.ListRepos(path)
            .ConvertAll(repo => new RepositoryNode(repo))
            .OrderBy(repo => repo.RepositoryName, StringComparer.OrdinalIgnoreCase)
            .ToList());

        var elapsed = Stopwatch.GetElapsedTime(startTimestamp);

        progress.ReportProgress(0.75f);

        LogInfo($"Load repositories from {path} - Complete: {repos.Count} repositor{(repos.Count == 1 ? "y" : "ies")} in {elapsed:hh\\:mm\\:ss\\.ffff}");

        App!.Invoke(_ =>
        {
            _originalNodeList = repos;
            _repositoryTree.AddObjects(repos);
        });

        progress.ReportProgress(1f);

        return repos.Count;
    }

    private async Task<TimeSpan> PullForSelectedRepositoryHandler(ITreeNode? repositoryTreeNode = null, ProgressTracker? progress = null, Action? filter = null, bool split = false)
    {
        float fraction = 1f / (filter is not null ? 4 : 3) / (split ? 2 : 1);
        progress?.IncrementProgress(fraction);

        var repositoryNode = GetRepositoryNode(repositoryTreeNode ?? _repositoryTree.SelectedObject);

        if (repositoryNode is null
            || repositoryNode.Status?.IsDirty == true
            || !repositoryNode.CurrentRepositoryHeadIsBehind
            || repositoryNode.HasError)
        {
            if (repositoryNode?.Status?.IsDirty == true)
            {
                LogError($"Pull for {repositoryNode.RepositoryName} - Error: Repository is dirty");
            }

            if (!split)
            {
                progress?.ReportProgress(1f);
            }

            return TimeSpan.Zero;
        }

        progress?.IncrementProgress(fraction);

        repositoryNode.HasError = false;
        repositoryNode.IsUpdating = true;
        RefreshTreeNode(repositoryNode);

        var startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            await Task.Run(() => RepositoryActions.Pull(repositoryNode.Repository));
        }
        catch (Exception ex)
        {
            repositoryNode.HasError = true;
            repositoryNode.ErrorMessage = GetTrimmedErrorMessage(ex.Message);
            LogError($"Pull for {repositoryNode.RepositoryName} - Error: {ex.Message}");
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            repositoryNode.IsUpdating = false;
            repositoryNode.Refresh();

            progress?.IncrementProgress(fraction);
            RefreshTreeNode(repositoryNode);

            if (!repositoryNode.HasError)
            {
                LogInfo($"Pull for {repositoryNode.RepositoryName} - Complete: {elapsed:hh\\:mm\\:ss\\.ffff}");
            }
        }

        if (filter is not null)
        {
            progress?.IncrementProgress(fraction);
            App!.Invoke(_ => filter());
        }

        if (!split)
        {
            progress?.ReportProgress(1f);
        }

        return Stopwatch.GetElapsedTime(startTimestamp);
    }

    private Task PullForAllRepositoriesHandler(ProgressTracker progress, Action? filter = null, bool split = false) =>
        ExecuteForAllRepositoriesAsync(
            "Pull",
            progress,
            NetworkMaxDegreeOfParallelism,
            node => PullForSelectedRepositoryHandler(node),
            filter,
            split,
            predicate: node => node.CurrentRepositoryHeadIsBehind && !node.HasError);

    private async Task<TimeSpan> FetchForSelectedRepositoryHandler(ITreeNode? repositoryTreeNode = null, ProgressTracker? progress = null, bool split = false)
    {
        float fraction = 1f / 3 / (split ? 2 : 1);
        progress?.IncrementProgress(fraction);

        var repositoryNode = GetRepositoryNode(repositoryTreeNode ?? _repositoryTree.SelectedObject);

        if (repositoryNode is null)
        {
            if (!split)
            {
                progress?.ReportProgress(1f);
            }

            return TimeSpan.Zero;
        }

        progress?.IncrementProgress(fraction);

        repositoryNode.HasError = false;
        repositoryNode.IsUpdating = true;
        RefreshTreeNode(repositoryNode);

        var startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            await Task.Run(() => RepositoryActions.Fetch(repositoryNode.Repository));
        }
        catch (Exception ex)
        {
            repositoryNode.HasError = true;
            repositoryNode.ErrorMessage = GetTrimmedErrorMessage(ex.Message);
            LogError($"Fetch for {repositoryNode.RepositoryName} - Error: {ex.Message}");
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            repositoryNode.IsUpdating = false;
            repositoryNode.Refresh();

            progress?.IncrementProgress(fraction);
            RefreshTreeNode(repositoryNode);

            if (!repositoryNode.HasError)
            {
                LogInfo($"Fetch for {repositoryNode.RepositoryName} - Complete: {elapsed:hh\\:mm\\:ss\\.ffff}");
            }
        }

        if (!split)
        {
            progress?.ReportProgress(1f);
        }

        return Stopwatch.GetElapsedTime(startTimestamp);
    }

    private Task FetchForAllRepositoriesHandler(ProgressTracker progress, bool split = false) =>
        ExecuteForAllRepositoriesAsync(
            "Fetch",
            progress,
            NetworkMaxDegreeOfParallelism,
            node => FetchForSelectedRepositoryHandler(node),
            split: split);

    private async Task<TimeSpan> RetrieveStatusForSelectedRepositoryHandler(ITreeNode? repositoryTreeNode = null, ProgressTracker? progress = null)
    {
        const float fraction = 1f / 3;
        progress?.IncrementProgress(fraction);

        var repositoryNode = GetRepositoryNode(repositoryTreeNode ?? _repositoryTree.SelectedObject);

        if (repositoryNode is null)
        {
            progress?.ReportProgress(1f);
            return TimeSpan.Zero;
        }

        progress?.IncrementProgress(fraction);

        repositoryNode.HasError = false;
        repositoryNode.IsUpdating = true;
        RefreshTreeNode(repositoryNode);

        var startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            repositoryNode.Status = await Task.Run(() => RepositoryActions.RetrieveStatus(repositoryNode.Repository));
        }
        catch (Exception ex)
        {
            repositoryNode.HasError = true;
            repositoryNode.ErrorMessage = GetTrimmedErrorMessage(ex.Message);
            LogError($"Retrieve status for {repositoryNode.RepositoryName} - Error: {ex.Message}");
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            repositoryNode.IsUpdating = false;
            repositoryNode.Refresh();

            progress?.IncrementProgress(fraction);
            RefreshTreeNode(repositoryNode);

            if (!repositoryNode.HasError)
            {
                LogInfo($"Retrieve status for {repositoryNode.RepositoryName} - Completed: {elapsed:hh\\:mm\\:ss\\.ffff}");
            }
        }

        progress?.ReportProgress(1f);

        return Stopwatch.GetElapsedTime(startTimestamp);
    }

    private Task RetrieveStatusForAllRepositoriesHandler(ProgressTracker progress) =>
        ExecuteForAllRepositoriesAsync(
            "Retrieve status",
            progress,
            Environment.ProcessorCount,
            node => RetrieveStatusForSelectedRepositoryHandler(node));

    private async Task ExecuteForAllRepositoriesAsync(
        string operationName,
        ProgressTracker progress,
        int maxDegreeOfParallelism,
        Func<RepositoryNode, Task> operation,
        Action? filter = null,
        bool split = false,
        Func<RepositoryNode, bool>? predicate = null)
    {
        float phaseFraction = 0.2f / (filter is not null ? 3 : 2) / (split ? 2 : 1);
        progress.IncrementProgress(phaseFraction);

        LogInfo($"{operationName} for all repositories - Started");

        var query = (_repositoryTree.Objects ?? []).OfType<RepositoryNode>();
        if (predicate is not null)
        {
            query = query.Where(predicate);
        }

        var repositoryNodes = query.ToList();

        progress.IncrementProgress(phaseFraction);

        if (repositoryNodes.Count is 0)
        {
            LogInfo($"{operationName} for all repositories - Skipped");

            if (!split)
            {
                progress.ReportProgress(1f);
            }

            return;
        }

        float perRepoFraction = ((1f / (split ? 2 : 1)) - (phaseFraction * 2) - (filter is not null ? phaseFraction : 0f)) / repositoryNodes.Count;
        var startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            await Parallel.ForEachAsync(
                repositoryNodes,
                new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism },
                async (repositoryNode, _) =>
                {
                    await operation(repositoryNode);
                    progress.IncrementProgress(perRepoFraction);
                });

            var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            LogInfo($"{operationName} for all repositories - Complete: {repositoryNodes.Count} repositories in {elapsed:hh\\:mm\\:ss\\.ffff}");
        }
        catch (Exception ex)
        {
            LogError($"{operationName} for all repositories - Error: {ex.Message}");
        }

        if (filter is not null)
        {
            progress.IncrementProgress(phaseFraction);
            App!.Invoke(_ => filter());
        }

        if (!split)
        {
            progress.ReportProgress(1f);
        }
    }

    private async Task CheckoutSelectedBranchHandler(ProgressTracker progress)
    {
        const float fraction = 1f / 5;
        progress.IncrementProgress(fraction);

        var selectedNode = _repositoryTree.SelectedObject;

        if (selectedNode is not BranchNode branchNode
            || !_repositoryTree.IsExpanded(_repositoryTree.GetParent(selectedNode))
            || branchNode.IsCurrentRepositoryHead)
        {
            if (selectedNode is BranchNode { IsCurrentRepositoryHead: true } headBranch)
            {
                LogError($"Checkout branch {headBranch.FriendlyName} - Error: Branch already checked-out");
            }

            progress.ReportProgress(1f);
            return;
        }

        progress.IncrementProgress(fraction);

        var repositoryNode = GetRepositoryNode(selectedNode);

        if (repositoryNode is null)
        {
            progress.ReportProgress(1f);
            return;
        }

        progress.IncrementProgress(fraction);

        repositoryNode.HasError = false;

        var branch = repositoryNode.Repository.Branches[branchNode.FriendlyName];
        if (branch is null)
        {
            progress.ReportProgress(1f);
            return;
        }

        progress.IncrementProgress(fraction);

        try
        {
            await Task.Run(() => LibGit2Sharp.Commands.Checkout(repositoryNode.Repository, branch));

            LogInfo($"Checkout branch {branch.FriendlyName} - Completed");
        }
        catch (Exception ex)
        {
            repositoryNode.HasError = true;
            repositoryNode.ErrorMessage = GetTrimmedErrorMessage(ex.Message);
            LogError($"Checkout branch {branch.FriendlyName} - Error: {ex.Message}");
        }
        finally
        {
            repositoryNode.Refresh();
            progress.IncrementProgress(fraction);
            RefreshTreeNode(repositoryNode);
        }

        progress.ReportProgress(1f);
    }

    private async Task DeleteSelectedBranchHandler(ProgressTracker progress)
    {
        const float fraction = 1f / 5;
        progress.IncrementProgress(fraction);

        var selectedNode = _repositoryTree.SelectedObject;

        if (selectedNode is not BranchNode branchNode
            || !_repositoryTree.IsExpanded(_repositoryTree.GetParent(selectedNode))
            || branchNode.IsCurrentRepositoryHead)
        {
            if (selectedNode is BranchNode { IsCurrentRepositoryHead: true } headBranch)
            {
                LogError($"Delete branch {headBranch.FriendlyName} - Error: Cannot delete branch while it is the repository HEAD");
            }

            progress.ReportProgress(1f);
            return;
        }

        progress.IncrementProgress(fraction);

        var repositoryNode = GetRepositoryNode(selectedNode);

        if (repositoryNode is null)
        {
            progress.ReportProgress(1f);
            return;
        }

        progress.IncrementProgress(fraction);

        repositoryNode.HasError = false;

        var branch = repositoryNode.Repository.Branches[branchNode.FriendlyName];
        if (branch is null)
        {
            progress.ReportProgress(1f);
            return;
        }

        progress.IncrementProgress(fraction);

        try
        {
            await Task.Run(() => repositoryNode.Repository.Branches.Remove(branch));

            LogInfo($"Delete branch {branch.FriendlyName} - Completed");
        }
        catch (Exception ex)
        {
            repositoryNode.HasError = true;
            repositoryNode.ErrorMessage = GetTrimmedErrorMessage(ex.Message);
            LogError($"Delete branch {branch.FriendlyName} - Error: {ex.Message}");
        }
        finally
        {
            repositoryNode.Refresh();
            progress.IncrementProgress(fraction);
            RefreshTreeNode(repositoryNode);
        }

        progress.ReportProgress(1f);
    }

    private async Task ResetSelectedBranchHandler(ProgressTracker progress, Action? filter = null)
    {
        float fraction = 1f / (filter is null ? 5 : 6);
        progress.IncrementProgress(fraction);

        var selectedNode = _repositoryTree.SelectedObject;

        if (selectedNode is not BranchNode branchNode
            || !_repositoryTree.IsExpanded(_repositoryTree.GetParent(selectedNode))
            || !branchNode.IsCurrentRepositoryHead)
        {
            progress.ReportProgress(1f);
            return;
        }

        progress.IncrementProgress(fraction);

        var repositoryNode = GetRepositoryNode(selectedNode);

        if (repositoryNode is null)
        {
            progress.ReportProgress(1f);
            return;
        }

        progress.IncrementProgress(fraction);

        repositoryNode.HasError = false;

        var branch = repositoryNode.Repository.Branches[branchNode.FriendlyName];
        if (branch is null)
        {
            progress.ReportProgress(1f);
            return;
        }

        progress.IncrementProgress(fraction);

        try
        {
            await Task.Run(() =>
            {
                RepositoryActions.Reset(repositoryNode.Repository, branch.Tip);
                repositoryNode.Status = RepositoryActions.RetrieveStatus(repositoryNode.Repository);
            });

            LogInfo($"Reset branch {branch.FriendlyName} - Completed");
        }
        catch (Exception ex)
        {
            repositoryNode.HasError = true;
            repositoryNode.ErrorMessage = GetTrimmedErrorMessage(ex.Message);
            LogError($"Reset branch {branch.FriendlyName} - Error: {ex.Message}");
        }
        finally
        {
            repositoryNode.Refresh();
            progress.IncrementProgress(fraction);
            RefreshTreeNode(repositoryNode);
        }

        if (filter is not null)
        {
            progress.IncrementProgress(fraction);
            App!.Invoke(_ => filter());
        }

        progress.ReportProgress(1f);
    }

    private void CopySelectedRepositoryPathToClipboardHandler()
    {
        var repositoryNode = GetRepositoryNode(_repositoryTree.SelectedObject);

        if (repositoryNode is null)
        {
            return;
        }

        App!.Clipboard?.TrySetClipboardData(Path.GetDirectoryName(repositoryNode.Repository.Info.WorkingDirectory)!);
    }

    private void RefreshTreeNode(RepositoryNode repositoryNode) =>
        App?.Invoke(_ => _repositoryTree.RefreshObject(repositoryNode));

    private static string GetTrimmedErrorMessage(string errorMessage) =>
        errorMessage.Length <= 50
            ? errorMessage
            : errorMessage[..47] + "...";

    private RepositoryNode? GetRepositoryNode(ITreeNode? treeNode)
    {
        if (treeNode is RepositoryNode repositoryNode)
        {
            return repositoryNode;
        }

        if (treeNode is not BranchNode)
        {
            return null;
        }

        var parent = _repositoryTree.GetParent(treeNode);
        return _repositoryTree.IsExpanded(parent) ? parent as RepositoryNode : null;
    }
}
