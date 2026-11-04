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
        private static readonly SemaphoreSlim lane = new SemaphoreSlim(1);
        private static TaskCompletionSource<bool> operationFinished;
        internal static bool Busy { get; private set; }
        private static int windows;
        private static double nextTick;
        private static readonly Dictionary<string, string> badges = new Dictionary<string, string>(StringComparer.Ordinal);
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
        internal static void Close() { windows--; }
        internal static void Refresh() => cache?.Invalidate();
        private static void FocusChanged(bool focused) { if (focused) Refresh(); }
        private static bool CanQuit() => !Busy;

        internal static Task<T> RunLocal<T>(Func<LocalChanges, T> operation) =>
            RunExclusive(project => Task.Run(() => operation(new LocalChanges(project))));

        internal static Task<T> RunSync<T>(Func<RemoteSync, T> operation) =>
            RunExclusive(project => Task.Run(() => operation(sync ??= new RemoteSync(project))));

        internal static Task<string> Pull(SyncComparison expected) => RunExclusive(async project =>
        {
            CheckoutSafety.CheckEditor();
            var backend = sync ??= new RemoteSync(project);
            var ready = await Task.Run(() => backend.PreparePull(expected));
            if (ready.Behind == 0) return "Already up to date with " + ready.Remote + "/" + ready.Branch + ".";
            var checkout = await Task.Run(() => backend.PrepareCheckout(ready));
            return await ApplyCheckout(ready.Local.ProjectPrefix, checkout.paths, "Applying fast-forward...",
                () => backend.FastForward(ready, checkout.lfsPaths));
        });

        internal static async Task<T> Browse<T>(Func<GitHistory, T> read)
        {
            // Opening a read-only tab just after a transfer can overlap its final comparison.
            while (Busy) await operationFinished.Task;
            return await RunExclusive(project => Task.Run(() => read(new GitHistory(project))));
        }

        internal static Task<string> SwitchBranch(BranchSnapshot expected, BranchRef target) => RunExclusive(async project =>
        {
            CheckoutSafety.CheckEditor();
            var git = new BranchCheckout(project);
            var checkout = await Task.Run(() => git.Prepare(expected, target));
            return await ApplyCheckout(expected.Local.ProjectPrefix, checkout.paths, "Switching to " + target.Name + "...",
                () => git.Apply(expected, target, checkout.lfsPaths));
        });

        private static async Task<string> ApplyCheckout(string prefix, string[] paths, string message, Func<string> apply)
        {
            CheckoutSafety.CheckEditor(prefix, paths);
            AssetDatabase.DisallowAutoRefresh();
            try
            {
                EditorUtility.DisplayProgressBar("Unity Git Control", message, 0.5f);
                return await Task.Run(apply);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                AssetDatabase.AllowAutoRefresh();
                AssetDatabase.Refresh();
            }
        }

        private static async Task<T> RunExclusive<T>(Func<string, Task<T>> operation)
        {
            if (Busy || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("Wait for Edit Mode and for the current Git operation, import or compilation to finish.");
            string project = Directory.GetParent(Application.dataPath).FullName;
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            operationFinished = finished;
            Busy = true;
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
            if (windows == 0 && !(VersionControlManager.activeVersionControlObject is FeasibilityProvider))
            {
                if (cache != null) Stop();
                return;
            }
            if (cache == null)
            {
                var reader = new GitStatusReader(Directory.GetParent(Application.dataPath).FullName);
                cache = new RepositoryCache(token =>
                {
                    lane.Wait(token);
                    try { return reader.Read(token); }
                    finally { lane.Release(); }
                });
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
            Changed?.Invoke();
            EditorApplication.RepaintProjectWindow();
        }

        private static void Draw(string guid, Rect rect)
        {
            if (badges.Count == 0 || Event.current.type != EventType.Repaint ||
                !badges.TryGetValue(AssetDatabase.GUIDToAssetPath(guid), out string badge)) return;
            badgeStyle ??= new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleRight };
            GUI.Label(new Rect(rect.xMax - 22, rect.y, 21, 16), badge, badgeStyle);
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
            Stop();
        }
    }
}
