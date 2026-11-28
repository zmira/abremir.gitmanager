using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;
using abremir.GitManager.Models;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace abremir.GitManager;

internal partial class RepositoryManager : Window
{
    public static event EventHandler<EventArgs>? UiInitialized;

    private const string GitRepoManagerWindowTitle = "abremir.GitManager";
    // Cap retained log lines in an O(1) queue to avoid unbounded growth and O(n) buffer shifts.
    private const int MaxLogLines = 2_000;

    private readonly FrameView _repositoryWindow;
    private readonly TreeView _repositoryTree;
    private readonly ScrollableCode _logWindow;
    private readonly ConcurrentQueue<LogItem> _logQueue = [];
    private readonly Queue<string> _logLines = new();
    private readonly CheckBox _filterByDirty;
    private readonly CheckBox _filterByBehind;
    private readonly CheckBox _filterByError;
    // Pre-indexed shortcut maps for O(1) KeyDown dispatch.
    private readonly Dictionary<Key, Action> _repositoryWindowKeyMap = [];
    private readonly Dictionary<Key, Action> _logWindowKeyMap = [];
    private List<RepositoryNode> _originalNodeList = [];
    private bool _processing;
    private string? _basePath;

    internal static List<ActionableCommand> ActionableCommands = [];

    public RepositoryManager()
    {
        LoadActionableCommands();

        _repositoryWindow = new()
        {
            Title = GitRepoManagerWindowTitle,
            Width = Dim.Fill(),
            Height = Dim.Fill(1),
            BorderStyle = LineStyle.Rounded,
        };

        var filterFrame = new FrameView
        {
            Height = 1,
            Width = Dim.Fill(),
            BorderStyle = LineStyle.None,
        };
        filterFrame.Margin.Thickness = Thickness.Empty;

        var filterLabel = new Label
        {
            Text = "Filter by:",
            X = 2,
        };

        filterFrame.Add(filterLabel);

        _filterByDirty = new CheckBox
        {
            Text = "Dirty (*)",
            X = Pos.Right(filterLabel) + 2,
        };

        filterFrame.Add(_filterByDirty);

        _filterByBehind = new CheckBox
        {
            Text = "Behind (↓)",
            X = Pos.Right(_filterByDirty) + 2,
        };

        filterFrame.Add(_filterByBehind);

        _filterByError = new CheckBox
        {
            Text = "Error",
            X = Pos.Right(_filterByBehind) + 2,
        };

        filterFrame.Add(_filterByError);

        _repositoryWindow.Add(filterFrame);

        var line = new Line
        {
            Y = Pos.Bottom(filterFrame)
        };

        _repositoryWindow.Add(line);

        _repositoryTree = new TreeView
        {
            Y = Pos.Bottom(line),
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            AllowLetterBasedNavigation = false,
        };
        _repositoryTree.ViewportSettings |= ViewportSettingsFlags.HasScrollBars;
        _repositoryTree.KeyBindings.Remove(Key.CursorRight);
        _repositoryTree.KeyBindings.Remove(Key.CursorLeft);
        _repositoryTree.KeyBindings.Remove(Key.CursorRight.WithCtrl);
        _repositoryTree.KeyBindings.Remove(Key.CursorLeft.WithCtrl);

        _repositoryTree.Style.ExpandableSymbol = new Rune('►');
        _repositoryTree.Style.CollapseableSymbol = new Rune('▼');

        var repositoryTreeContextMenu = new PopoverMenu([]);

        MenuItem[] GetContextMenuItems()
        {
            var selectedObject = _repositoryTree.SelectedObject;
            var branchNodeIsSelected = selectedObject is BranchNode && _repositoryTree.IsExpanded(_repositoryTree.GetParent(selectedObject));
            var selectedNodeIsVisible = branchNodeIsSelected || selectedObject is RepositoryNode;

            var repositoryNode = branchNodeIsSelected
                ? _repositoryTree.GetParent(selectedObject) as RepositoryNode
                : selectedObject as RepositoryNode;

            var isDirty = selectedNodeIsVisible && repositoryNode?.Status?.IsDirty == true;

            List<MenuItem> branchItems = [];
            List<MenuItem> repoItems = [];
            List<MenuItem> dirtyItems = [];
            List<MenuItem> windowItems = [];

            foreach (var command in ActionableCommands)
            {
                if (branchNodeIsSelected && command.Target.HasFlag(Target.BranchNode))
                {
                    branchItems.Add(new MenuItem(command.Description, null, command.Action, command.Shortcut));
                }

                if (selectedNodeIsVisible && command.Target.HasFlag(Target.RepositoryNode))
                {
                    if (command.Type is CommandType.ViewChangesInSelectedRepository)
                    {
                        if (isDirty)
                        {
                            dirtyItems.Add(new MenuItem(command.Description, null, command.Action, command.Shortcut));
                        }
                    }
                    else
                    {
                        repoItems.Add(new MenuItem(command.Description, null, command.Action, command.Shortcut));
                    }
                }

                if (command.Target.HasFlag(Target.RepositoryWindow))
                {
                    windowItems.Add(new MenuItem(command.Description, null, command.Action, command.Shortcut));
                }
            }

            return [.. branchItems, .. repoItems, .. dirtyItems, .. windowItems];
        }

        _repositoryTree.MouseEvent += (_, e) =>
        {
            if (e.Flags.HasFlag(MouseFlags.RightButtonPressed))
            {
                repositoryTreeContextMenu.Root = new Menu(GetContextMenuItems());
                repositoryTreeContextMenu.MakeVisible(e.ScreenPosition);
                e.Handled = true;
            }
        };

        _repositoryWindow.Add(_repositoryTree);

        Add(_repositoryWindow);

        var statusBarItems = new Shortcut[]
        {
            new(Key.Q.WithAlt, "_Quit", () => App!.RequestStop()),
            new(Key.H.WithAlt, "_Help", ShowHelp)
        };

        var statusBar = new StatusBar(statusBarItems);

        Add(statusBar);

        _logWindow = new()
        {
            Title = "logs",
            Y = Pos.Bottom(_repositoryWindow),
            Width = Dim.Fill(),
            Height = 10,
            Visible = false,
            BorderStyle = LineStyle.Rounded,
            SyntaxHighlighter = null,
        };

        var logsViewContextMenu = new PopoverMenu([
            .. ActionableCommands.Where(
                command => command.Target.HasFlag(Target.LogWindow)).Select(
                    command => new MenuItem(command.Description, null, command.Action, command.Shortcut))]);

        _logWindow.MouseEvent += (_, e) =>
        {
            if (e.Flags.HasFlag(MouseFlags.RightButtonPressed))
            {
                logsViewContextMenu.MakeVisible(e.ScreenPosition);
                e.Handled = true;
            }
        };

        Add(_logWindow);

        _repositoryWindow.KeyDown += (_, k) =>
        {
            if (_repositoryWindowKeyMap.TryGetValue(k, out var action))
            {
                action();
                k.Handled = true;
            }
        };

        _logWindow.KeyDown += (_, k) =>
        {
            if (_logWindowKeyMap.TryGetValue(k, out var action))
            {
                action();
                k.Handled = true;
            }
        };

        _filterByDirty.Activated += (_, _) => FilterRepositoryList();
        _filterByBehind.Activated += (_, _) => FilterRepositoryList();
        _filterByError.Activated += (_, _) => FilterRepositoryList();

        Initialized += (s, _) =>
        {
            (s as View)?.App!.Popovers?.Register(repositoryTreeContextMenu);
            (s as View)?.App!.Popovers?.Register(logsViewContextMenu);

            App!.AddTimeout(TimeSpan.FromMilliseconds(100), () =>
            {
                if (!_logQueue.IsEmpty)
                {
                    while (_logQueue.TryDequeue(out var log))
                    {
                        // TODO: text color based on LogType  => revisit once https://github.com/gui-cs/Terminal.Gui/pull/1628 has been merged
                        _logLines.Enqueue($"{log.Timestamp:yyyy\\-MM\\-dd HH\\:mm\\:ss\\.ffff} {log.Message}");
                        if (_logLines.Count > MaxLogLines)
                        {
                            _logLines.Dequeue();
                        }
                    }

                    _logWindow.Text = string.Join(Environment.NewLine, _logLines) + Environment.NewLine;
                    _logWindow.VerticalScrollBar.Value = _logWindow.VerticalScrollBar.ScrollableContentSize;

                    if (_logWindow.Visible)
                    {
                        _logWindow.SetNeedsDraw();
                    }
                }

                return true;
            });

            UiInitialized?.Invoke(s, EventArgs.Empty);
        };
    }

    public void LoadRepositories(string? path = null, bool getStatus = true)
    {
        if (path is null && _basePath is null)
        {
            return;
        }

        if (path is not null && _basePath is null)
        {
            _basePath = path;
            _repositoryWindow.Title = GitRepoManagerWindowTitle + " - " + _basePath;
        }

        int repositoryCount = 0;
        ResetLogWindow();

        WrapProgress(CommandType.LoadRepositories, async progress => repositoryCount = await LoadRepositoriesHandler(_basePath!, progress));

        if (repositoryCount is 0)
        {
            ToggleLogWindowVisibility(true);
        }
        else if (getStatus)
        {
            RetrieveStatusForAllRepositories();
        }

        if (!UpdateFilterStatus())
        {
            FilterRepositoryList();
        }

        _repositoryTree.SetFocus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeOriginalNodes();
        }

        base.Dispose(disposing);
    }

    private void DisposeOriginalNodes()
    {
        foreach (var node in _originalNodeList)
        {
            node.Dispose();
        }

        _originalNodeList = [];
    }

    private void LogInfo(string message) =>
        Log(LogType.Information, message);

    private void LogWarning(string message) =>
        Log(LogType.Warning, message);

    private void LogError(string message) =>
        Log(LogType.Error, message);

    private void ResetLogWindow()
    {
        _logQueue.Clear();
        _logLines.Clear();
        _logWindow.Text = string.Empty;
    }

    private void Log(LogType logType, string message) =>
        _logQueue.Enqueue(new(DateTimeOffset.Now, logType, message));

    private void ToggleLogWindowVisibility(bool? visible = null)
    {
        if (_logWindow.Visible == visible)
        {
            return;
        }

        _logWindow.Visible = visible ?? !_logWindow.Visible;

        _repositoryWindow.Height = _logWindow.Visible
            ? _repositoryWindow.Height - _logWindow.Height
            : _repositoryWindow.Height + _logWindow.Height;

        if (_logWindow.Visible)
        {
            _logWindow.SetFocus();
        }
        else
        {
            _repositoryTree.SetFocus();
        }
    }

    private void ShowHelp()
    {
        StringBuilder aboutMessage = new();
        aboutMessage.AppendLine(string.Empty);

        foreach (var command in ActionableCommands)
        {
            aboutMessage.AppendLine($"{command.Shortcut} - {command.Description}".PadLeft(4).PadRight(60));
        }

        MessageBox.Query(App!, "Help", aboutMessage.ToString(), buttons: "_Close");
    }

    private void CopySelectedRepositoryPathToClipboard() =>
        CopySelectedRepositoryPathToClipboardHandler();

    private void CheckoutSelectedBranch() =>
        WrapProgress(CommandType.CheckoutSelectedBranch, CheckoutSelectedBranchHandler);

    private void DeleteSelectedBranch() =>
        WrapProgress(CommandType.DeleteSelectedBranch, DeleteSelectedBranchHandler);

    private void ToggleExpandSelectedRepositoryNode()
    {
        var repositoryNode = _repositoryTree.SelectedObject;

        if (repositoryNode is BranchNode)
        {
            repositoryNode = _repositoryTree.GetParent(repositoryNode);
        }

        if (repositoryNode is null)
        {
            return;
        }

        if (_repositoryTree.IsExpanded(repositoryNode))
        {
            _repositoryTree.Collapse(repositoryNode);
        }
        else
        {
            _repositoryTree.Expand(repositoryNode);
        }
    }

    private void ExpandAll()
    {
        _repositoryTree.SelectedObject = null;
        _repositoryTree.ExpandAll();
    }

    private void CollapseAll()
    {
        _repositoryTree.SelectedObject = null;
        _repositoryTree.CollapseAll();
    }

    private void FetchForSelectedRepository() =>
        WrapProgress(CommandType.FetchForSelectedRepository, progress => FetchForSelectedRepositoryHandler(progress: progress));

    private void FetchForAllRepositories() =>
        WrapProgress(CommandType.FetchForAllRepositories, progress => FetchForAllRepositoriesHandler(progress));

    private void PullForSelectedRepository() =>
        WrapProgress(CommandType.PullForSelectedRepository, progress => PullForSelectedRepositoryHandler(progress: progress, filter: FilterRepositoryList));

    private void PullForAllRepositories() =>
        WrapProgress(CommandType.PullForAllRepositories, progress => PullForAllRepositoriesHandler(progress, FilterRepositoryList));

    private void ResetSelectedBranch() =>
        WrapProgress(CommandType.ResetSelectedBranch, progress => ResetSelectedBranchHandler(progress, FilterRepositoryList));

    private void RetrieveStatusForSelectedRepository() =>
        WrapProgress(CommandType.RetrieveStatusForSelectedRepository, progress => RetrieveStatusForSelectedRepositoryHandler(progress: progress));

    private void RetrieveStatusForAllRepositories() =>
        WrapProgress(CommandType.RetrieveStatusForAllRepositories, RetrieveStatusForAllRepositoriesHandler);

    private void UpdateSelectedRepository() =>
        WrapProgress(CommandType.UpdateSelectedRepository, async progress =>
        {
            await FetchForSelectedRepositoryHandler(progress: progress, split: true);
            await PullForSelectedRepositoryHandler(progress: progress, split: true);
            progress.ReportProgress(1f);
        });

    private void UpdateAllRepositories() =>
        WrapProgress(CommandType.UpdateAllRepositories, async progress =>
        {
            await FetchForAllRepositoriesHandler(progress, split: true);
            await PullForAllRepositoriesHandler(progress, split: true);
            progress.ReportProgress(1f);
        });

    private void ViewChangesInSelectedRepository()
    {
        var repositoryNode = GetRepositoryNode(_repositoryTree.SelectedObject);
        if (repositoryNode is null)
        {
            return;
        }

        ObservableCollection<ChangedItem> changedItems = [];

        WrapProgress(CommandType.ViewChangesInSelectedRepository, async progress =>
        {
            progress.ReportProgress(0.25f);
            var items = await Task.Run(() => RepositoryActions.GetChanges(repositoryNode.Repository).OrderBy(item => item.Path).ToList());
            changedItems = new ObservableCollection<ChangedItem>(items);
            progress.ReportProgress(1f);
        });

        using var viewer = new RepositoryChangesViewer(repositoryNode.RepositoryName, changedItems);
        App!.Run(viewer);
    }

    private void WrapProgress(CommandType commandType, Func<ProgressTracker, Task> trackerAction)
    {
        if (_processing)
        {
            return;
        }

        _processing = true;

        try
        {
            using var tracker = new ProgressTracker(commandType, trackerAction);
            App!.Run(tracker);
            _ = UpdateFilterStatus();
        }
        finally
        {
            _processing = false;
        }
    }

    private void ChangeBaseDirectory()
    {
        if (_processing)
        {
            return;
        }

        using var directorySelection = new OpenDialog
        {
            Title = "Change base directory",
            Text = "Select new base directory to search for git repositories",
            OpenMode = OpenMode.Directory,
            Path = _basePath ?? string.Empty,
            ShadowStyle = ShadowStyles.None,
        };

        App!.Run(directorySelection);

        if (!directorySelection.Canceled && !string.IsNullOrWhiteSpace(directorySelection.Path))
        {
            _basePath = null;
            LoadRepositories(directorySelection.Path);
        }
    }

    private void FilterRepositoryList()
    {
        var filterDirty = _filterByDirty.Enabled && _filterByDirty.Value is CheckState.Checked;
        var filterBehind = _filterByBehind.Enabled && _filterByBehind.Value is CheckState.Checked;
        var filterError = _filterByError.Enabled && _filterByError.Value is CheckState.Checked;

        IReadOnlyList<RepositoryNode> targetNodes;
        if (!filterDirty && !filterBehind && !filterError)
        {
            targetNodes = _originalNodeList;
        }
        else
        {
            List<RepositoryNode> filtered = new(_originalNodeList.Count);
            foreach (var node in _originalNodeList)
            {
                if (filterDirty && node.Status?.IsDirty != true)
                {
                    continue;
                }

                if (filterBehind && !node.CurrentRepositoryHeadIsBehind)
                {
                    continue;
                }

                if (filterError && !node.HasError)
                {
                    continue;
                }

                filtered.Add(node);
            }

            targetNodes = filtered;
        }

        var currentObjects = _repositoryTree.Objects;
        if (currentObjects is null || !currentObjects.SequenceEqual(targetNodes))
        {
            _repositoryTree.SelectedObject = null;
            _repositoryTree.ClearObjects();
            _repositoryTree.AddObjects(targetNodes);
        }
    }

    private bool UpdateFilterStatus()
    {
        bool hasDirty = false;
        bool hasBehind = false;
        bool hasError = false;

        foreach (var node in _originalNodeList)
        {
            if (!hasDirty && node.Status?.IsDirty == true)
            {
                hasDirty = true;
            }

            if (!hasBehind && node.CurrentRepositoryHeadIsBehind)
            {
                hasBehind = true;
            }

            if (!hasError && node.HasError)
            {
                hasError = true;
            }

            if (hasDirty && hasBehind && hasError)
            {
                break;
            }
        }

        bool swap = false;

        if (!hasDirty && _filterByDirty.Value is CheckState.Checked)
        {
            swap = true;
            _filterByDirty.Value = CheckState.UnChecked;
        }

        if (!hasBehind && _filterByBehind.Value is CheckState.Checked)
        {
            swap = true;
            _filterByBehind.Value = CheckState.UnChecked;
        }

        if (!hasError && _filterByError.Value is CheckState.Checked)
        {
            swap = true;
            _filterByError.Value = CheckState.UnChecked;
        }

        _filterByDirty.Enabled = hasDirty;
        _filterByBehind.Enabled = hasBehind;
        _filterByError.Enabled = hasError;

        if (swap)
        {
            FilterRepositoryList();
        }

        return swap;
    }

    private void LoadActionableCommands()
    {
        var copyPathKey = (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? Key.C : Key.Y).WithCtrl;

        ActionableCommands =
        [
            new(CommandType.CopyPathToClipboard, Target.RepositoryNode, "Copy repository path to clipboard", copyPathKey, CopySelectedRepositoryPathToClipboard),

            // branch specific commands
            new(CommandType.CheckoutSelectedBranch, Target.BranchNode, "Checkout selected branch", Key.C, CheckoutSelectedBranch),
            new(CommandType.ResetSelectedBranch, Target.BranchNode, "Reset selected branch", Key.R, ResetSelectedBranch),
            new(CommandType.DeleteSelectedBranch, Target.BranchNode, "Delete selected branch", Key.D, DeleteSelectedBranch),

            // single repository commands
            new(CommandType.RetrieveStatusForSelectedRepository, Target.RepositoryNode, "Retrieve status for selected repository", Key.S, RetrieveStatusForSelectedRepository),
            new(CommandType.FetchForSelectedRepository, Target.RepositoryNode, "Fetch for selected repository", Key.F, FetchForSelectedRepository),
            new(CommandType.PullForSelectedRepository, Target.RepositoryNode, "Pull for selected repository", Key.P, PullForSelectedRepository),
            new(CommandType.UpdateSelectedRepository, Target.RepositoryNode, "Update selected repository", Key.Y, UpdateSelectedRepository),
            new(CommandType.ViewChangesInSelectedRepository, Target.RepositoryNode, "View Changes in selected repository", Key.V, ViewChangesInSelectedRepository),
            new(CommandType.ExpandSelectedNode, Target.RepositoryNode, "Expand selected repository node", Key.CursorRight, ToggleExpandSelectedRepositoryNode),
            new(CommandType.CollapseSelectedNode, Target.RepositoryNode, "Collapse selected repository node", Key.CursorLeft, ToggleExpandSelectedRepositoryNode),

            // bulk repository commands
            new(CommandType.RetrieveStatusForAllRepositories, Target.RepositoryWindow, "Retrieve status for all repositories", Key.S.WithShift, RetrieveStatusForAllRepositories),
            new(CommandType.FetchForAllRepositories, Target.RepositoryWindow, "Fetch for all repositories", Key.F.WithShift, FetchForAllRepositories),
            new(CommandType.PullForAllRepositories, Target.RepositoryWindow, "Pull for all repositories", Key.P.WithShift, PullForAllRepositories),
            new(CommandType.UpdateAllRepositories, Target.RepositoryWindow, "Update all repositories", Key.Y.WithShift, UpdateAllRepositories),

            // generic commands
            new(CommandType.LoadRepositories, Target.RepositoryWindow, "Reload all repositories", Key.F5, () => LoadRepositories()),
            new(CommandType.ExpandAllNodes, Target.RepositoryWindow, "Expand all repository nodes", Key.CursorRight.WithCtrl, ExpandAll),
            new(CommandType.CollapseAllNodes, Target.RepositoryWindow, "Collapse all repository nodes", Key.CursorLeft.WithCtrl, CollapseAll),
            new(CommandType.ToggleLogWindow, Target.RepositoryWindow | Target.LogWindow, "Toggle log window view", Key.L.WithCtrl, () => ToggleLogWindowVisibility()),
            new(CommandType.ResetLogWindow, Target.RepositoryWindow | Target.LogWindow, "Reset Log Window", Key.K.WithCtrl, ResetLogWindow),
            new(CommandType.ChangeBaseDirectory, Target.RepositoryWindow | Target.LogWindow, "Change base directory", Key.O.WithCtrl, ChangeBaseDirectory),
            new(CommandType.ShowHelp, Target.RepositoryWindow | Target.LogWindow, "Show help", Key.H.WithAlt, ShowHelp)
        ];

        _repositoryWindowKeyMap.Clear();
        _logWindowKeyMap.Clear();

        foreach (var command in ActionableCommands)
        {
            if (command.Target.HasFlag(Target.RepositoryNode)
                || command.Target.HasFlag(Target.BranchNode)
                || command.Target.HasFlag(Target.RepositoryWindow))
            {
                _repositoryWindowKeyMap.TryAdd(command.Shortcut, command.Action);
            }

            if (command.Target.HasFlag(Target.LogWindow))
            {
                _logWindowKeyMap.TryAdd(command.Shortcut, command.Action);
            }
        }
    }
}
