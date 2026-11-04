using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.VersionControl;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace UnityGitControl.Editor
{
    // Fixed fixture path keeps this spike independent of production discovery and parsing.
    [InitializeOnLoad]
    internal static class StatusProbe
    {
        private const string AssetPath = "Assets/M1Sample.txt";
        private static Process process;
        private static Task<string> output;
        private static Task<string> errors;
        private static string changedGuid;

        static StatusProbe()
        {
            EditorApplication.projectWindowItemOnGUI += Draw;
            AssemblyReloadEvents.beforeAssemblyReload += Clear;
            EditorApplication.quitting += Clear;
        }

        [MenuItem("Tools/Unity Git Control/M1 Check Sample Status")]
        private static void Run()
        {
            if (process != null || !(VersionControlManager.activeVersionControlObject is FeasibilityProvider))
                return;

            try
            {
                var info = new ProcessStartInfo("git",
                    "--no-optional-locks --literal-pathspecs status --porcelain=v1 -z --untracked-files=all -- " + AssetPath)
                {
                    WorkingDirectory = Directory.GetParent(Application.dataPath).FullName,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                process = Process.Start(info);
                output = process.StandardOutput.ReadToEndAsync();
                errors = process.StandardError.ReadToEndAsync();
                EditorApplication.update += Poll;
            }
            catch (Exception ex)
            {
                Clear();
                Debug.LogWarning("M1 status could not start. Check Git for Windows. " + ex.GetType().Name);
            }
        }

        private static void Poll()
        {
            if (!process.HasExited || !output.IsCompleted || !errors.IsCompleted)
                return;

            var success = process.ExitCode == 0 && output.Status == TaskStatus.RanToCompletion
                && errors.Status == TaskStatus.RanToCompletion;
            var changed = success && output.Result.Length > 0;
            Clear();
            if (!success)
            {
                Debug.LogWarning("M1 status failed. Check Git and the test project working tree.");
                return;
            }
            changedGuid = changed ? AssetDatabase.AssetPathToGUID(AssetPath) : null;
            Debug.Log(changed ? "M1 status: sample changed" : "M1 status: sample clean or absent");
            EditorApplication.RepaintProjectWindow();
        }

        internal static void Clear()
        {
            EditorApplication.update -= Poll;
            changedGuid = null;
            if (process != null)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill();
                }
                catch (InvalidOperationException) { /* Exited during cleanup. */ }
                finally
                {
                    process.Dispose();
                    process = null;
                }
            }
            EditorApplication.RepaintProjectWindow();
        }

        private static void Draw(string guid, Rect rect)
        {
            if (guid == changedGuid && Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(rect.xMax - 8, rect.y, 7, 7), Color.yellow);
        }
    }
}
