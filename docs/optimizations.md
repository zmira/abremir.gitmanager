# Performance & Resource Optimizations

This document summarizes the performance, concurrency, memory, and resource-management optimizations implemented across the codebase.

## 1. Repository Discovery (`RepositoryLister.cs`)

- **Early directory pruning (`ExcludedDirectories`)**: Skips common build, dependency, and cache directories (`node_modules`, `bin`, `obj`, `packages`, `target`, `dist`, `build`, `out`, `vendor`, `__pycache__`) using a case-insensitive `FrozenSet<string>`, alongside dot-prefixed directories.
- **Safe, non-recursive symlink/reparse traversal (`DirectoryEnumerationOptions`)**: Uses `Directory.EnumerateDirectories` with `IgnoreInaccessible = true` and `AttributesToSkip = FileAttributes.ReparsePoint` to avoid permission exceptions and symlink loops.
- **Stop descending inside Git repositories (`ScanDirectory`)**: Checks for a `.git` directory or file first; once a repository root is found, its subdirectories are not scanned.
- **Parallel directory scanning (`ListRepos`, `ScanDirectory`)**: Scans candidate subdirectories in parallel at shallow depths (`depth < 2`) with `Parallel.ForEach` bounded to `Environment.ProcessorCount`, collecting valid repositories into a `ConcurrentBag<Repository>` so nested folder hierarchies still utilize all cores.
- **Single-probe repository opening (`TryOpenValidRepository`)**: Opens `new Repository(folder)` directly (catching `RepositoryNotFoundException`) instead of probing `.git` twice via `Repository.IsValid(folder)`, and disposes `Repository` instances that are bare, unborn, detached, remote-head, or non-tracking.

## 2. Tree Node Caching & Lifecycle (`Models/RepositoryNode.cs`, `Models/BranchNode.cs`)

- **Precomputed `BranchNode.Text`**: `BranchNode` computes its formatted display string once in the constructor (`BuildBranchText()`) and stores it in `_text`, avoiding repeated string allocations on every UI redraw.
- **Lazy branch building & cached `RepositoryNode.Text`**: `RepositoryNode` caches `_text` and `_currentRepositoryHeadIsBehind`, and lazily builds `Children` via `BuildBranches()` only when first accessed (invalidated via `Volatile.Write(ref _children, null)` in `Refresh()`). Collapsed repositories incur zero `BranchNode` allocations or `Repository.Branches` interop on load/refresh.
- **Targeted state updates**: Property setters (`Status`, `IsUpdating`, `HasError`, `ErrorMessage`) call `UpdateText()` directly, while `Refresh()` rebuilds branch nodes and head-behind state only when repository state actually changes.
- **Deterministic disposal (`IDisposable`)**: `RepositoryNode` is `sealed` and implements `IDisposable` to dispose its underlying LibGit2Sharp `Repository` when nodes are cleared or `RepositoryManager` is disposed (`DisposeOriginalNodes()`).

## 3. Git Operations & Credential Caching (`RepositoryActions.cs`)

- **Lock-free single-flight credential lookup (`_credentials`)**: Replaces check-then-act dictionary access with `ConcurrentDictionary<string, Lazy<(string? Username, string? Password)>>` using `StringComparer.OrdinalIgnoreCase` and `LazyThreadSafetyMode.ExecutionAndPublication`. Concurrent fetch/pull tasks for the same host share a single `git credential fill` process invocation instead of spawning duplicate processes.
- **Synchronous credential helper without async-over-sync**: `FetchCredentialsFromGit` runs synchronously with `using var process` and closes `StandardInput` immediately after writing the query, avoiding thread-pool overhead and `GetAwaiter().GetResult()` deadlock risks inside LibGit2Sharp's synchronous `CredentialsProvider` callback.
- **Single-pass diffing (`GetChanges`)**: Computes `using var repositoryPatch = repository.Diff.Compare<Patch>(...)` once and iterates it directly, eliminating the prior double diff (`TreeChanges` + `Patch`) and `O(n²)` `FirstOrDefault` path matching, while ensuring the native `Patch` is disposed.
- **Remote resolution (`GetRemote`)**: Resolves the current branch's configured `RemoteName` first, falling back to `"origin"` and then the first configured remote.

## 4. UI Responsiveness & Progress Tracking (`ProgressTracker.cs`, `RepositoryManager.cs`)

- **Event-driven progress dialog (`ProgressTracker`)**: Replaces the 100 ms polling `AddTimeout` loop and `Processing` flag with an `Initialized` async handler that awaits `trackerAction(this)` and closes the dialog via `App?.Invoke(...)` in a `finally` block.
- **Thread-safe lock-free & throttled progress updates**: `IncrementProgress(float delta)` uses `Volatile.Read` and an `Interlocked.CompareExchange` CAS loop so parallel repository tasks can safely report incremental progress without locks. `UpdateProgressBar` throttles UI-thread `App?.Invoke` dispatches to changes `>= 0.01f` (`UiReportThreshold`) or boundary values (`0f` / `1f`) to avoid flooding the main loop.
- **Line-bounded log queue (`RepositoryManager._logLines`)**: Uses a `Queue<string>` capped at `MaxLogLines` (`2_000` lines) instead of concatenating strings or shifting a `StringBuilder` buffer (`O(1)` `Dequeue()` trimming).
- **O(1) keyboard shortcut dispatch**: Pre-indexes `ActionableCommands` into `_repositoryWindowKeyMap` and `_logWindowKeyMap` (`Dictionary<Key, Action>`) in `LoadActionableCommands()`, replacing linear `List.Find` scans on every `KeyDown` event.
- **Single-pass & zero-copy filtering (`FilterRepositoryList`, `UpdateFilterStatus`)**:
  - `FilterRepositoryList()` fast-paths when no filters are active (comparing directly against `_originalNodeList` without copying), otherwise iterates `_originalNodeList` once into a pre-sized `List<RepositoryNode>`, and only resets tree objects when `!currentObjects.SequenceEqual(targetNodes)`.
  - `UpdateFilterStatus()` checks dirty/behind/error flags in a single loop with early exit once all three are `true`, replacing three separate `.Any()` passes.
- **Consistent dialog disposal**: `ViewChangesInSelectedRepository()` and `ChangeBaseDirectory()` dispose `RepositoryChangesViewer` and `OpenDialog` deterministically with `using`.

## 5. Async Offloading & Bounded Bulk Execution (`RepositoryManagerHandlers.cs`)

- **Unified bounded bulk runner (`ExecuteForAllRepositoriesAsync`)**: Consolidates bulk `Fetch`, `Pull`, and `RetrieveStatus` loops into one helper backed by `Parallel.ForEachAsync` with optional pre-filtering (`predicate`).
  - `PullForAllRepositoriesHandler` pre-filters to repositories where `CurrentRepositoryHeadIsBehind && !HasError`, avoiding task scheduling for up-to-date repositories.
  - Network-bound operations (`Fetch`, `Pull`) use `NetworkMaxDegreeOfParallelism` (`Math.Clamp(Environment.ProcessorCount, 2, 8)`) to avoid saturating connections or thread pools.
  - CPU/disk-bound status checks (`RetrieveStatus`) use `Environment.ProcessorCount`.
- **Background offloading**: Blocking LibGit2Sharp calls (`ListRepos`, `Pull`, `Fetch`, `RetrieveStatus`, `Checkout`, `Branches.Remove`, `Reset`, `GetChanges`) run inside `Task.Run(...)`, keeping the Terminal.Gui main loop responsive.
- **Zero-allocation timing (`Stopwatch.GetTimestamp` / `Stopwatch.GetElapsedTime`)**: Replaces `new Stopwatch()` allocations across handlers with static timestamp helpers.
- **Direct branch lookup & safe UI marshaling**: Uses `repositoryNode.Repository.Branches[branchNode.FriendlyName]` instead of `.First(...)` linear scans, and marshals tree refreshes (`RefreshTreeNode`) and filter callbacks onto the UI thread via `App?.Invoke`.

## 6. Minor Fixes & Robustness (`RepositoryChangesViewer.cs`, `Models/CommandType.cs`, `RepositoryManager.cs`)

- **`RepositoryChangesViewer.cs`**: Uses `changedItems.Count > 0 ? changedItems[0].Patch : string.Empty` instead of LINQ `.Any()`/`.First()`, and bounds-checks `ValueChanged` indices before indexing `changedItems`.
- **`Models/CommandType.cs` & `RepositoryManager.cs`**: Adds dedicated `ExpandSelectedNode` and `CollapseSelectedNode` enum values and fixes `ExpandAllNodes` command mapping.
