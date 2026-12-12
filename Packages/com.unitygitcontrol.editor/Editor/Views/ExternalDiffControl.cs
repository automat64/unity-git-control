using System;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine.UIElements;

namespace UnityGitControl.Editor
{
    internal sealed class ExternalDiffControl : VisualElement
    {
        private const string Preference = "UnityGitControl.DiffViewer";
        private const string Page = "Preferences/Unity Git Control";
        private static readonly string[] Labels = { "Configured Git tool (diff.tool)", "Visual Studio Code", "WinMerge", "Beyond Compare" };
        private static readonly string[] Tools = { "", "vscode", "winmerge", "bc" };

        internal ExternalDiffControl(string id, Func<string, Task> compare)
        {
            var row = WorkspaceUI.Box(this, "ugc-actions");
            var open = new Button { name = id, text = "Open external diff" };
            row.Add(open);
            row.Add(new Button(() => SettingsService.OpenUserPreferences(Page)) { text = "Viewer…" });
            var status = new Label { enableRichText = false };
            status.style.whiteSpace = WhiteSpace.Normal;
            Add(status);
            open.clicked += async () =>
            {
                open.SetEnabled(false);
                status.text = "Opening external diff…";
                try
                {
                    await compare(EditorPrefs.GetString(Preference, ""));
                    status.text = "External diff finished.";
                }
                catch (Exception ex) { status.text = ex.Message; }
                finally { open.SetEnabled(true); }
            };
        }

        [SettingsProvider]
        private static SettingsProvider Preferences() => new SettingsProvider(Page, SettingsScope.User)
        {
            guiHandler = _ =>
            {
                int current = Math.Max(0, Array.IndexOf(Tools, EditorPrefs.GetString(Preference, "")));
                int selected = EditorGUILayout.Popup("External diff viewer", current, Labels);
                if (selected != current) EditorPrefs.SetString(Preference, Tools[selected]);
                var updates = PackageUpdates.Shared;
                bool enabled = updates.Automatic;
                bool check = EditorGUILayout.ToggleLeft("Check GitHub for package updates once a day", enabled);
                if (enabled != check) updates.Automatic = check;
            }
        };
    }
}
