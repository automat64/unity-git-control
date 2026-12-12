using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityGitControl.Editor
{
    internal sealed class PackageUpdateBanner : VisualElement
    {
        private readonly PackageUpdates service;
        private readonly Label summary, status;
        private readonly Button update, notes, dismiss;

        [MenuItem("Window/Unity Git Control/Check for Updates")]
        private static void CheckForUpdates()
        {
            ChangesWindow.Open();
            _ = PackageUpdates.Shared.Check(true, DateTime.UtcNow);
        }

        internal PackageUpdateBanner(PackageUpdates service)
        {
            this.service = service;
            name = "package-updates";
            AddToClassList("ugc-actions");
            var description = WorkspaceUI.Box(this, "ugc-update-description");
            summary = new Label { name = "update-summary", enableRichText = false };
            description.Add(summary);
            status = new Label { name = "update-status", enableRichText = false };
            description.Add(status);
            update = new Button(StartUpdate) { name = "package-update", text = "Update" };
            notes = new Button(() => Application.OpenURL(GitHubReleases.Repository + "/releases/tag/v" + service.Available))
                { name = "update-notes", text = "Release notes" };
            dismiss = new Button(() => service.Dismiss(DateTime.UtcNow)) { name = "dismiss-update" };
            Add(update);
            Add(notes);
            Add(dismiss);
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                service.Changed += Render;
                Render();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => service.Changed -= Render);
            Render();
        }

        private void StartUpdate()
        {
            if (ChangesWindow.HasCommitDraft())
            {
                status.text = "Updating reloads scripts. Finish your commit or copy and clear the draft first.";
                return;
            }
            _ = service.Update();
        }

        internal void Render()
        {
            bool offer = service.Available != null;
            style.display = offer || service.Notice != null ? DisplayStyle.Flex : DisplayStyle.None;
            summary.text = offer ? "Unity Git Control " + service.Available + " is available" : "";
            summary.style.display = offer ? DisplayStyle.Flex : DisplayStyle.None;
            status.text = service.Notice ?? (offer ? "Installed version " + service.Current : "");
            update.style.display = notes.style.display = offer ? DisplayStyle.Flex : DisplayStyle.None;
            update.tooltip = offer ? "Install v" + service.Available + " with Package Manager. Unity may reload scripts." : "";
            dismiss.style.display = service.Checking || service.Installing ? DisplayStyle.None : DisplayStyle.Flex;
            dismiss.text = offer ? "Remind me later" : "Dismiss";
        }
    }
}
