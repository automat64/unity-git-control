using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;
using UnityGitControl.Core;

namespace UnityGitControl.Editor
{
    public sealed partial class ChangesWindow
    {
        private VisualElement conflictPanel;
        private DropdownField conflictFile;
        private Label conflictDetails, mergePageNumber;
        private TextField mergePreview;
        private Button resolve;
        private ConflictReview conflict;
        private int mergePage;

        private void CreateConflictPanel(VisualElement parent)
        {
            conflictPanel = new VisualElement();
            parent.Add(conflictPanel);
            WorkspaceUI.Cell(conflictPanel, "ugc-section", "Conflict review");
            conflictFile = new DropdownField("Conflicted path") { name = "conflict-path" };
            conflictPanel.Add(conflictFile);
            conflictFile.RegisterValueChangedCallback(_ => ShowConflict(null, ""));
            conflictPanel.Add(new Button(() => RunConflict(false)) { name = "inspect-conflict", text = "Inspect / preview merge" });
            conflictDetails = TextLabel();
            conflictDetails.name = "conflict-details";
            conflictPanel.Add(conflictDetails);
            mergePreview = new TextField { name = "merge-output", multiline = true, isReadOnly = true };
            mergePreview.AddToClassList("ugc-preview");
            mergePreview.verticalScrollerVisibility = ScrollerVisibility.Auto;
            conflictPanel.Add(mergePreview);
            var pages = WorkspaceUI.Box(conflictPanel, "ugc-actions");
            pages.Add(new Button(() => ShowMergePage(mergePage - 1)) { text = "Previous" });
            mergePageNumber = TextLabel(); pages.Add(mergePageNumber);
            pages.Add(new Button(() => ShowMergePage(mergePage + 1)) { text = "Next" });
            resolve = new Button(() => RunConflict(true)) { name = "apply-merge", text = "Replace file and stage merge" };
            conflictPanel.Add(resolve);
            ShowConflict(null, "");
        }

        private void SetConflictPaths(List<string> paths)
        {
            conflictPanel.style.display = paths.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            if (paths.SequenceEqual(conflictFile.choices)) return;
            conflictFile.choices = paths;
            conflictFile.SetValueWithoutNotify(paths.FirstOrDefault() ?? "");
            ShowConflict(null, "Inspect a path to see its base, ours and theirs revisions.");
        }

        private void ShowConflict(ConflictReview result, string notice)
        {
            conflict = result;
            conflictDetails.text = notice;
            bool clean = result?.Output != null;
            resolve.SetEnabled(clean);
            mergePreview.style.display = mergePageNumber.parent.style.display = clean ? DisplayStyle.Flex : DisplayStyle.None;
            if (clean) ShowMergePage(0);
        }

        private void ShowMergePage(int wanted)
        {
            if (conflict?.Output == null) return;
            int last = (conflict.Output.Length - 1) / PageSize;
            mergePage = Math.Max(0, Math.Min(last, wanted));
            int start = mergePage * PageSize;
            mergePreview.SetValueWithoutNotify(conflict.Output.Substring(start, Math.Min(PageSize, conflict.Output.Length - start)));
            mergePageNumber.text = (mergePage + 1) + " / " + (last + 1);
        }

        private async void RunConflict(bool applyMerge)
        {
            if (RepositorySession.Busy || (applyMerge && conflict?.Output == null)) return;
            int version = viewVersion;
            string path = conflictFile.value;
            var approved = conflict;
            ShowConflict(null, applyMerge ? "Applying reviewed merge…" : "Reading Git stages…");
            rootVisualElement.SetEnabled(false);
            try
            {
                if (applyMerge)
                {
                    string result = await RepositorySession.ResolveConflict(approved);
                    if (version == viewVersion) feedback.text = result;
                }
                else
                {
                    var review = await RepositorySession.InspectConflict(path);
                    if (version == viewVersion && conflictFile.value == path)
                        ShowConflict(review, review.Details + (review.Output == null ? "" :
                            "\nProposed merged file below. Applying replaces this working file and stages only this path. A backup retains the original working file."));
                }
            }
            catch (Exception ex)
            {
                if (version == viewVersion) { ShowConflict(null, ex.Message); feedback.text = ex.Message; }
            }
            finally { if (version == viewVersion) rootVisualElement.SetEnabled(true); }
        }
    }
}
