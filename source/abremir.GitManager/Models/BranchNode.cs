using Terminal.Gui.Views;

namespace abremir.GitManager.Models;

/// <summary>
/// Represents a git branch in the repository tree with a precomputed display label
/// to avoid per-frame string allocations during UI redraws.
/// </summary>
internal class BranchNode : TreeNode
{
    private readonly string _text;

    public string FriendlyName { get; }
    public BranchStatus? Status { get; }
    public BranchTrackingDetails TrackingDetails { get; }
    public bool IsGone { get; }
    public bool IsCurrentRepositoryHead { get; }

    public BranchNode(
        string friendlyName,
        bool isCurrentRepositoryHead,
        bool isGone,
        BranchStatus? status,
        BranchTrackingDetails trackingDetails)
    {
        FriendlyName = friendlyName;
        IsCurrentRepositoryHead = isCurrentRepositoryHead;
        IsGone = isGone;
        Status = status;
        TrackingDetails = trackingDetails;
        _text = BuildBranchText();
    }

    public override string Text => _text;

    private string BuildBranchText()
    {
        var status = IsCurrentRepositoryHead && Status?.IsDirty is true
            ? $" +{Status.Value.Added} ~{Status.Value.Modified} -{Status.Value.Removed}"
            : string.Empty;
        var statusSymbol = IsGone
            ? " ≠"
            : IsCurrentRepositoryHead && Status?.IsDirty is false
                ? " ≡"
                : string.Empty;

        return $"{FriendlyName}{status}{statusSymbol} ↓{TrackingDetails.BehindBy} ↑{TrackingDetails.AheadBy}";
    }
}
