namespace abremir.GitManager.Models;

internal enum CommandType
{
    CopyPathToClipboard,
    CheckoutSelectedBranch,
    DeleteSelectedBranch,
    ExpandSelectedNode,
    CollapseSelectedNode,
    ExpandAllNodes,
    CollapseAllNodes,
    FetchForSelectedRepository,
    FetchForAllRepositories,
    ShowHelp,
    ToggleLogWindow,
    PullForSelectedRepository,
    PullForAllRepositories,
    ResetSelectedBranch,
    RetrieveStatusForSelectedRepository,
    RetrieveStatusForAllRepositories,
    UpdateSelectedRepository,
    UpdateAllRepositories,
    ResetLogWindow,
    LoadRepositories,
    ViewChangesInSelectedRepository,
    ChangeBaseDirectory
}
