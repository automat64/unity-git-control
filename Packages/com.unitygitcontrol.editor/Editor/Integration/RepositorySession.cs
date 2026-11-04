using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.VersionControl;
using UnityEngine;
using UnityGitControl.Core;
using UnityGitControl.GitCli;

namespace UnityGitControl.Editor
{
    [InitializeOnLoad]
    internal static class RepositorySession
    {
        private static RepositoryCache cache;
        private static int windows;
        private static double nextTick;
        private static readonly HashSet<string> badges = new HashSet<string>(StringComparer.Ordinal);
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
        }

        internal static void Open() { windows++; Refresh(); }
        internal static void Close() { windows--; }
        internal static void Refresh() => cache?.Invalidate();
        private static void FocusChanged(bool focused) { if (focused) Refresh(); }

        private static void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < nextTick) return;
            nextTick = now + 0.2;
            if (windows == 0 && !(VersionControlManager.activeVersionControlObject is FeasibilityProvider))
            {
                if (cache != null) Stop();
                return;
            }
            if (cache == null)
            {
                var reader = new GitStatusReader(Directory.GetParent(Application.dataPath).FullName);
                cache = new RepositoryCache(reader.Read);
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
                        badges.Add(group.Path.Substring(State.ProjectPrefix.Length));
            Changed?.Invoke();
            EditorApplication.RepaintProjectWindow();
        }

        private static void Draw(string guid, Rect rect)
        {
            if (badges.Count != 0 && Event.current.type == EventType.Repaint &&
                badges.Contains(AssetDatabase.GUIDToAssetPath(guid)))
                EditorGUI.DrawRect(new Rect(rect.xMax - 8, rect.y, 7, 7), Color.yellow);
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
            Stop();
        }
    }
}
