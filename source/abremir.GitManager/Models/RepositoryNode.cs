using LibGit2Sharp;
using Terminal.Gui.Views;

namespace abremir.GitManager.Models;

/// <summary>
/// Represents a git repository in the tree, caching its formatted label and branch children
/// across UI redraws and owning the underlying <see cref="LibGit2Sharp.Repository"/> lifetime.
/// </summary>
internal sealed class RepositoryNode : TreeNode, IDisposable
{
    private bool _currentRepositoryHeadIsBehind;
    private IList<ITreeNode>? _children;
    private string _text = string.Empty;
    private RepositoryStatus? _status;
    private bool _isUpdating;
    private bool _hasError;
    private string _errorMessage = string.Empty;
    private bool _disposed;

    public RepositoryNode(Repository repository)
    {
        Repository = repository;
        RepositoryName = Path.GetFileName(Path.GetDirectoryName(repository.Info.WorkingDirectory))!;
        Refresh();
    }

    public string RepositoryName { get; }
    public Repository Repository { get; }

    public RepositoryStatus? Status
    {
        get => _status;
        set
        {
            _status = value;
            UpdateText();
        }
    }

    public bool IsUpdating
    {
        get => _isUpdating;
        set
        {
            _isUpdating = value;
            UpdateText();
        }
    }

    public bool HasError
    {
        get => _hasError;
        set
        {
            _hasError = value;
            UpdateText();
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set
        {
            _errorMessage = value;
            UpdateText();
        }
    }

    public bool CurrentRepositoryHeadIsBehind => _currentRepositoryHeadIsBehind;

    // Lazily build branch nodes on first access so collapsed repositories incur no branch allocation cost on load/refresh.
    public override IList<ITreeNode> Children
    {
        get
        {
            if (_disposed)
            {
                return [];
            }

            var children = Volatile.Read(ref _children);
            if (children is null)
            {
                children = BuildBranches();
                Volatile.Write(ref _children, children);
            }

            return children;
        }
    }

    public override string Text => _text;

    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        var head = Repository.Head;
        var isBehind = head?.TrackingDetails.BehindBy > 0;

        _currentRepositoryHeadIsBehind = isBehind;
        Volatile.Write(ref _children, null);
        UpdateText();
    }

    public void UpdateText()
    {
        _text = $"{RepositoryName}{(_currentRepositoryHeadIsBehind ? " ↓" : string.Empty)}{(_status?.IsDirty == true ? " *" : string.Empty)}{(_isUpdating ? " ♦" : string.Empty)}{(_hasError ? $" [{_errorMessage}]" : string.Empty)}";
    }

    private List<ITreeNode> BuildBranches()
    {
        BranchStatus? headStatus = _status is not null
            ? new BranchStatus(_status.IsDirty, _status.Added.Count(), _status.Modified.Count(), _status.Removed.Count())
            : null;

        return Repository.Branches
            .Where(branch => !branch.IsRemote)
            .OrderByDescending(branch => branch.IsCurrentRepositoryHead ? 1 : 0)
            .ThenBy(branch => branch.FriendlyName)
            .Select<Branch, ITreeNode>(branch => new BranchNode(
                branch.FriendlyName,
                branch.IsCurrentRepositoryHead,
                branch.TrackedBranch?.Tip is null,
                branch.IsCurrentRepositoryHead ? headStatus : null,
                new BranchTrackingDetails(branch.TrackingDetails.BehindBy, branch.TrackingDetails.AheadBy)))
            .ToList();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Repository.Dispose();
    }
}
