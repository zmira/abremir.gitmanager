using LibGit2Sharp;

namespace abremir.GitManager.Models;

internal record struct ChangedItem(string Path, ChangeKind Status, string Patch)
{
    public override readonly string ToString() =>
        GetChangeKindSymbol() + Path;

    private readonly string GetChangeKindSymbol() =>
        Status switch
        {
            ChangeKind.Added => "(A) ",
            ChangeKind.Deleted => "(D) ",
            ChangeKind.Modified => "(M) ",
            ChangeKind.Renamed => "(R) ",
            ChangeKind.Copied => "(C) ",
            ChangeKind.Ignored => "(I) ",
            ChangeKind.TypeChanged => "(T) ",
            ChangeKind.Unreadable => "(?) ",
            ChangeKind.Conflicted => "(!) ",
            _ => string.Empty
        };
}
