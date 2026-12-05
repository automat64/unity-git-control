using System;
using System.Linq;
using System.Threading;
using UnityEditor.UIElements;
using UnityEngine.UIElements;
using UnityGitControl.Core;

namespace UnityGitControl.Editor
{
    public sealed partial class ChangesWindow
    {
        private const int PageSize = 5000;
        private LocalReview review;
        private RepositoryState displayedState;
        private bool rebuilding;
        private int viewVersion, page;
        private string previewText;
        private Label feedback, pageNumber;
        private VisualElement panel, localActions;
        private TextField preview, message;
        private Toggle includeExtras;
        private Button apply;
        private DropdownField diffPath;

        private void CreateLocalActions(VisualElement parent)
        {
            message = new TextField { multiline = true, name = "commit-message", tooltip = "Commit message" };
            message.textEdition.placeholder = "Write a commit message…";
            WorkspaceUI.Cell(parent, "ugc-section", "Commit message");
            parent.Add(message);
            WorkspaceUI.Cell(parent, "ugc-section", "Review changes");
            localActions = WorkspaceUI.Box(parent, "ugc-actions");
            foreach (LocalAction action in Enum.GetValues(typeof(LocalAction)))
            {
                var button = new ToolbarButton(() => BeginReview(action))
                {
                    name = "review-" + action, text = action + "…", tooltip = action == LocalAction.Revert
                        ? "Restore modified or deleted working files from the index. Unstage a staged deletion first."
                        : "Review " + action.ToString().ToLowerInvariant() + " before applying"
                };
                localActions.Add(button);
            }

            feedback = TextLabel();
            feedback.name = "local-result";
            feedback.AddToClassList("ugc-notice");
            feedback.text = "Review the affected paths before applying an action.";
            parent.Add(feedback);
            panel = new VisualElement();
            parent.Add(panel);
            preview = new TextField { multiline = true, isReadOnly = true, name = "local-preview" };
            preview.AddToClassList("ugc-preview");
            preview.verticalScrollerVisibility = ScrollerVisibility.Auto;
            panel.Add(preview);
            var pages = new Toolbar();
            pages.Add(new ToolbarButton(() => ShowPage(page - 1)) { text = "Previous" });
            pageNumber = TextLabel();
            pages.Add(pageNumber);
            pages.Add(new ToolbarButton(() => ShowPage(page + 1)) { text = "Next" });
            panel.Add(pages);
            diffPath = new DropdownField("Compare file") { name = "review-diff-path" };
            panel.Add(diffPath);
            panel.Add(new ExternalDiffControl("review-external-diff", tool => RepositorySession.OpenExternalDiff(review, diffPath.value, tool)));
            includeExtras = new Toggle("Include all listed staged paths outside my selection") { name = "include-extras" };

            panel.Add(includeExtras);
            apply = new Button(ApplyReview) { name = "apply-review" };
            panel.Add(apply);
            panel.Add(new Button(() => ClearReview("Review closed.")) { text = "Cancel" });
            includeExtras.RegisterValueChangedCallback(_ => UpdateApply());
            message.RegisterValueChangedCallback(_ => UpdateApply());
            list.selectionChanged += _ =>
            {
                if (!rebuilding && review != null) ClearReview("Selection changed. Start a fresh review.");
            };
            panel.style.display = DisplayStyle.None;
        }

        private void ClearReview(string notice)
        {
            review = null;
            message.SetEnabled(true);
            previewText = null;
            panel.style.display = DisplayStyle.None;
            feedback.text = notice;
        }

        private async void BeginReview(LocalAction action)
        {
            if (RepositorySession.Busy) return;
            int version = viewVersion;
            var keys = list.selectedItems.OfType<ChangeGroup>().Select(g => g.Path).ToArray();
            ClearReview("Reading changes…");
            rootVisualElement.SetEnabled(false);
            try
            {
                var result = await RepositorySession.RunLocal(git => git.Review(action, keys, CancellationToken.None));
                if (version != viewVersion) return;
                review = result;
                diffPath.choices = result.Paths.ToList();
                diffPath.SetValueWithoutNotify(diffPath.choices[0]);
                string extras = result.Extras.Count == 0 ? "" : "\nOutside selection:\n" + string.Join("\n", result.Extras) + "\n";
                previewText = "Affected paths:\n" + string.Join("\n", result.Paths) + "\n" + extras + "\n" + result.Diff;
                panel.style.display = DisplayStyle.Flex;
                bool commit = action == LocalAction.Commit;
                feedback.text = commit ? "Review the entire staged commit on " + result.Branch + "."
                    : action == LocalAction.Revert ? "Deleted files will be restored. Unstaged edits to the listed files will be discarded. The staged versions are preserved."
                    : result.PartiallyStaged ? "Partially staged files selected. Review the change to the staged version."
                    : "Review the change to the index. Working files will be preserved.";
                message.SetEnabled(commit);
                includeExtras.style.display = result.Extras.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                includeExtras.SetValueWithoutNotify(false);
                apply.text = commit ? "Commit locally" : action + " reviewed paths";
                ShowPage(0);
                UpdateApply();
            }
            catch (Exception ex) { if (version == viewVersion) ClearReview(ex.Message); }
            finally { if (version == viewVersion) rootVisualElement.SetEnabled(true); }
        }

        private void ShowPage(int requested)
        {
            if (previewText == null) return;
            int last = (previewText.Length - 1) / PageSize;
            page = Math.Max(0, Math.Min(requested, last));
            int start = page * PageSize;
            preview.SetValueWithoutNotify(previewText.Substring(start, Math.Min(PageSize, previewText.Length - start)));
            pageNumber.text = "Page " + (page + 1) + " / " + (last + 1);
        }

        private void UpdateApply()
        {
            apply.SetEnabled(review != null && (review.Action != LocalAction.Commit || !string.IsNullOrWhiteSpace(message.value))
                && (review.Extras.Count == 0 || includeExtras.value));
        }

        private async void ApplyReview()
        {
            if (review == null || RepositorySession.Busy || !apply.enabledSelf) return;
            var approved = review;
            string commitMessage = message.value;
            bool confirmed = includeExtras.value;
            int version = viewVersion;
            ClearReview("Applying reviewed change…");
            rootVisualElement.SetEnabled(false);
            try
            {
                string result = approved.Action == LocalAction.Revert ? await RepositorySession.Revert(approved)
                    : await RepositorySession.RunLocal(git => git.Apply(approved, commitMessage, confirmed, CancellationToken.None));
                if (version != viewVersion) return;
                feedback.text = result;
                if (approved.Action == LocalAction.Commit) message.SetValueWithoutNotify("");
            }
            catch (Exception ex) { if (version == viewVersion) feedback.text = ex.Message; }
            finally { if (version == viewVersion) rootVisualElement.SetEnabled(true); }
        }
    }
}
