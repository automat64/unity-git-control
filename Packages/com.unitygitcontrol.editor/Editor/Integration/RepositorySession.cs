using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using VersionControlManager = UnityEditor.VersionControl.VersionControlManager;
using UnityEngine;
using UnityGitControl.Core;
using UnityGitControl.GitCli;

namespace UnityGitControl.Editor
{
    [InitializeOnLoad]
    internal static class RepositorySession
    {
        private static RepositoryCache cache;
        private static RemoteSync sync;
        private static readonly HashSet<CancellationTokenSource> backgroundReads = new HashSet<CancellationTokenSource>();
        private static readonly SemaphoreSlim lane = new SemaphoreSlim(1);
        private static TaskCompletionSource<bool> operationFinished;
        internal static bool Busy { get; private set; }
        private static int windows;
        private static double nextTick;
        private static readonly Dictionary<string, string> badges = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> lockBadges = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static LockSnapshot Locks { get; private set; }
        internal static void SetLocks(LockSnapshot snapshot)
        {
            Locks = snapshot;
            lockBadges.Clear();
            if (snapshot != null && State != null && State.Root == snapshot.Root && State.Branch == snapshot.Branch)
                foreach (var item in snapshot.Locks)
                    if (item.Path.StartsWith(State.ProjectPrefix, StringComparison.Ordinal))
                        lockBadges[item.Path.Substring(State.ProjectPrefix.Length)] = item.Mine ? "L" : "L*";
            EditorApplication.RepaintProjectWindow();
        }

        private static GUIStyle badgeStyle;
        internal static event Action Changed;
        internal static RepositoryState State => cache?.State;
        internal static string Error => cache?.Error;

        static RepositorySession()
        {
            EditorApplication.update += Tick;
            EditorApplication.projectChanged += Refresh;
            EditorApplication.focusChanged += FocusChanged;
            EditorApplication.projectWindowItemOnGUI += Draw;
            AssemblyReloadEvents.beforeAssemblyReload += Shutdown;
            EditorApplication.quitting += Shutdown;
            EditorApplication.wantsToQuit += CanQuit;
        }

        internal static void Open() { windows++; Refresh(); }
        internal static void Close() { if (--windows == 0) CancelBackgroundReads(); }
        internal static void Refresh() => cache?.Invalidate();
        private static void FocusChanged(bool focused) { if (focused) Refresh(); }
        private static bool CanQuit()
        {
            if (!Busy) return true;
            EditorUtility.DisplayDialog("Unity Git Control", "A Git operation is still running. Wait for it to finish, then quit Unity again.", "OK");
            return false;
        }

        private static void CancelBackgroundReads()
        {
            foreach (var read in backgroundReads) read.Cancel();
        }

        private static T ReadInLane<T>(CancellationToken token, Func<T> read)
        {
            lane.Wait(token);
            try { token.ThrowIfCancellationRequested(); return read(); }
            finally { lane.Release(); }
        }

        internal static Task<SyncComparison> ReadComparison(string remote, string branch, bool freshStatus = false)
        {
            var state = freshStatus ? null : State;
            return RunRead((project, token) =>
                (sync ??= new RemoteSync(project)).InspectLocalRefs(remote, branch, state, token));
        }

        internal static Task<IReadOnlyList<SetupCheck>> ReadSetup() =>
            RunRead((project, token) => GitSetup.Inspect(args => GitProcess.Run(project, args, token)));

        // These reads compare immutable Git objects. A viewer may remain open while Unity runs other Git actions.
        internal static Task OpenExternalDiff(LocalReview review, string path, string tool) =>
            Task.Run(() => GitExternalDiff.Open(review, path, tool));

        internal static Task OpenExternalDiff(string root, string parent, string commit, HistoryPath file, string tool) =>
            Task.Run(() => GitExternalDiff.Open(root, parent, commit, file, tool));

        private static async Task<T> RunRead<T>(Func<string, CancellationToken, T> inspect, CancellationToken cancellation = default)
        {
            var project = Directory.GetParent(Application.dataPath).FullName;
            using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            backgroundReads.Add(read);
            var token = read.Token;
            try
            {
                var result = await Task.Run(() => ReadInLane(token, () => inspect(project, token)), token);
                token.ThrowIfCancellationRequested();
                return result;
            }
            finally { backgroundReads.Remove(read); }
        }

        internal static Task<T> RunLocal<T>(Func<LocalChanges, T> operation) =>
            RunExclusive(project => Task.Run(() => operation(new LocalChanges(project))));

        internal static Task<(LocalReview, SetupCheck)> ReadStaged(string[] groups, CancellationToken token) =>
            RunRead((project, read) =>
            {
                var git = new LocalChanges(project);
                return (git.Review(LocalAction.CommitSelected, groups, read, includePatch: false), git.CommitIdentity(read));
            }, token);

        internal static Task<string> ReadFileDiff(LocalReview review, string path, CancellationToken token) =>
            RunRead((_, read) => LocalChanges.FileDiff(review, path, read), token);

        internal static Task<string> DeleteUntracked(LocalReview review) => RunExclusive(project =>
            ApplyCheckout(review.ProjectPrefix, new List<string>(review.Paths).ToArray(), "Deleting untracked files...",
                beforeWrite => new LocalChanges(project).Delete(review, beforeWrite)));

        internal static Task<string> Revert(LocalReview review) => RunExclusive(project =>
        {
            IReadOnlyDictionary<string, string> guids = null;
            return ApplyCheckout(review.ProjectPrefix, new List<string>(review.Paths).ToArray(), "Reverting reviewed files...",
                beforeWrite => new LocalChanges(project).Revert(review, restorations =>
                {
                    guids = restorations;
                    beforeWrite();
                }), () => CheckoutSafety.CheckRestoredGuids(guids),
                CheckoutSafety.MissingDataAssets(review.ProjectPrefix, review.Paths, review.WorkingHashes));
        });

        internal static Task<T> RunSync<T>(Func<RemoteSync, T> operation) =>
            RunExclusive(project => Task.Run(() => operation(sync ??= new RemoteSync(project))));

        internal static Task<T> RunLocks<T>(Func<LfsLocks, T> operation) => RunExclusive(project =>
        {
            // Check Unity edits after the server replies. Only the worker waits for the Editor.
            var editor = TaskScheduler.FromCurrentSynchronizationContext();
            void CheckRelease(string prefix, string path) =>
                Task.Factory.StartNew(() => CheckoutSafety.CheckLockRelease(prefix, path), CancellationToken.None,
                    TaskCreationOptions.None, editor).GetAwaiter().GetResult();
            return Task.Run(() => operation(new LfsLocks(project, CheckRelease)));
        });

        internal static Task<T> RunLockRules<T>(Func<LockRules, T> operation) =>
            RunExclusive(project => Task.Run(() => operation(new LockRules(project))));

        private static string MergeTool => Path.Combine(EditorApplication.applicationContentsPath, "Tools", "UnityYAMLMerge.exe");

        internal static Task<ConflictReview> InspectConflict(string path) => RunExclusive(project =>
        {
            string tool = MergeTool;
            return Task.Run(() => new YamlConflicts(project, tool).Review(path));
        });

        internal static Task<string> ResolveConflict(ConflictReview review) => RunExclusive(project =>
        {
            string tool = MergeTool;
            return ApplyCheckout(review.Prefix, new[] { review.Path }, "Applying reviewed merge...",
                beforeWrite => new YamlConflicts(project, tool).Apply(review, beforeWrite));
        });

        internal static Task<string> Pull(SyncComparison expected) => RunExclusive(async project =>
        {
            CheckoutSafety.CheckEnvironment();
            var backend = sync ??= new RemoteSync(project);
            var ready = await Task.Run(() => backend.PreparePull(expected));
            if (ready.Behind == 0) return "Already up to date with " + ready.Remote + "/" + ready.Branch + ".";
            var checkout = await Task.Run(() => backend.PrepareCheckout(ready));
            return await ApplyCheckout(ready.Local.ProjectPrefix, checkout.paths, "Applying fast-forward...",
                beforeWrite => backend.FastForward(ready, checkout.lfsPaths, beforeWrite));
        });

        internal static async Task<T> Browse<T>(Func<GitHistory, T> read)
        {
            // Opening a read-only tab just after a transfer can overlap its final comparison.
            while (Busy) await operationFinished.Task;
            return await RunExclusive(project => Task.Run(() => read(new GitHistory(project))));
        }

        internal static Task<string> SwitchBranch(BranchSnapshot expected, BranchRef target) => RunExclusive(async project =>
        {
            CheckoutSafety.CheckEnvironment();
            var git = new BranchCheckout(project);
            var checkout = await Task.Run(() => git.Prepare(expected, target));
            return await ApplyCheckout(expected.Local.ProjectPrefix, checkout.paths, "Switching to " + target.Name + "...",
                beforeWrite => git.Apply(expected, target, checkout.lfsPaths, beforeWrite));
        });

        internal static async Task<string> ApplyCheckout(string prefix, string[] paths, string message, Func<Action, string> apply,
            Action checkBeforeWrite = null, string[] restoredAssets = null)
        {
            CheckoutSafety.CheckEditor(prefix, paths, restoredAssets != null);
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var permission = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = Task.Run(() => apply(() =>
            {
                ready.SetResult(true);
                if (!permission.Task.GetAwaiter().GetResult()) throw new OperationCanceledException();
            }));

            // Preparation can fail before reaching the worktree write.
            if (await Task.WhenAny(worker, ready.Task) == worker) return await worker;
            bool suppressing = false, writing = false;
            try
            {
                AssetDatabase.DisallowAutoRefresh();
                suppressing = true;
                EditorUtility.DisplayProgressBar("Unity Git Control", message, 0.5f);
                CheckoutSafety.CheckEditor(prefix, paths, restoredAssets != null);
                checkBeforeWrite?.Invoke();
                writing = true;
                permission.SetResult(true);
                // Git stays on the worker. The Editor must not pump another callback from
                // this check through disk replacement, lock cleanup, and the asset refresh.
                return worker.GetAwaiter().GetResult();
            }
            finally
            {
                try
                {
                    if (permission.TrySetResult(false))
                    {
                        try { await worker; } // Let the worker release any preparation locks.
                        catch (OperationCanceledException) { }
                    }
                }
                finally
                {
                    EditorUtility.ClearProgressBar();
                    if (suppressing) AssetDatabase.AllowAutoRefresh();
                    if (writing && restoredAssets == null) AssetDatabase.Refresh();
                    if (writing && restoredAssets != null)
                    {
                        foreach (string asset in restoredAssets)
                            if (File.Exists(asset)) AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
                    }
                }
            }
        }

        private static async Task<T> RunExclusive<T>(Func<string, Task<T>> operation)
        {
            if (PackageUpdates.Shared.Installing)
                throw new InvalidOperationException("Wait for Package Manager to finish updating Unity Git Control.");
            if (Busy || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("Wait for Edit Mode and for the current Git operation, import or compilation to finish.");
            string project = Directory.GetParent(Application.dataPath).FullName;
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            operationFinished = finished;
            Busy = true;
            CancelBackgroundReads();
            EditorApplication.LockReloadAssemblies();
            try
            {
                await lane.WaitAsync();
                try { return await operation(project); }
                finally { lane.Release(); }
            }
            finally
            {
                Busy = false;
                Refresh();
                finished.SetResult(true);
                EditorApplication.UnlockReloadAssemblies();
            }
        }

        private static void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < nextTick || Busy) return;
            nextTick = now + 0.2;
            if (Locks != null && DateTime.UtcNow - Locks.CheckedUtc >= TimeSpan.FromMinutes(2)) SetLocks(null);
            if (windows == 0 && !(VersionControlManager.activeVersionControlObject is FeasibilityProvider))
            {
                if (cache != null) Stop();
                return;
            }
            if (cache == null)
            {
                var reader = new GitStatusReader(Directory.GetParent(Application.dataPath).FullName);
                cache = new RepositoryCache(token => ReadInLane(token, () => reader.Read(token)));
                cache.Changed += Publish;
            }
            cache.Tick(now);
        }

        private static void Publish()
        {
            badges.Clear();
            if (State != null)
                foreach (var group in State.Groups)
                    if (group.Path.StartsWith(State.ProjectPrefix, StringComparison.Ordinal))
                        badges[group.Path.Substring(State.ProjectPrefix.Length)] = Badge(group);
            if (Locks != null && (State?.Root != Locks.Root || State.Branch != Locks.Branch)) SetLocks(null);
            Changed?.Invoke();
            EditorApplication.RepaintProjectWindow();
        }

        private static void Draw(string guid, Rect rect)
        {
            if ((badges.Count == 0 && lockBadges.Count == 0) || Event.current.type != EventType.Repaint) return;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            badges.TryGetValue(path, out string badge);
            lockBadges.TryGetValue(path, out string ownership);
            if (badge == null && ownership == null) return;
            if (ownership != null && badge != "!") badge = (badge ?? "") + " " + ownership;
            badgeStyle ??= new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleRight };
            GUI.Label(new Rect(rect.xMax - 38, rect.y, 37, 16), badge, badgeStyle);
        }

        private static string Badge(ChangeGroup group)
        {
            bool staged = false, modified = false;
            foreach (var path in group.Members)
            {
                if (path.Conflict) return "!";
                staged |= path.Staged;
                modified |= path.Unstaged || path.Untracked;
            }
            return staged ? (modified ? "S*" : "S") : "*";
        }

        private static void Stop()
        {
            cache?.Dispose();
            cache = null;
            SetLocks(null);
            badges.Clear();
            EditorApplication.RepaintProjectWindow();
        }

        private static void Shutdown()
        {
            EditorApplication.update -= Tick;
            EditorApplication.projectChanged -= Refresh;
            EditorApplication.focusChanged -= FocusChanged;
            EditorApplication.projectWindowItemOnGUI -= Draw;
            AssemblyReloadEvents.beforeAssemblyReload -= Shutdown;
            EditorApplication.quitting -= Shutdown;
            EditorApplication.wantsToQuit -= CanQuit;
            CancelBackgroundReads();
            Stop();
        }
    }
}
