using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.UIElements;
using UnityGitControl.Core;
using UnityGitControl.GitCli;

namespace UnityGitControl.Editor
{
    internal sealed class CommitDraft
    {
        internal LocalReview Review { get; private set; }
        internal bool NeedsSelection { get; private set; }
        internal string IdentityIssue { get; private set; }
        internal bool CanCommit => Review != null && !NeedsSelection && IdentityIssue == null;

        internal int[] RestoreSelection(ISet<string> previous, IReadOnlyList<ChangeGroup> visible, string message)
        {
            var retained = Enumerable.Range(0, visible.Count).Where(i => previous.Contains(visible[i].Path)).ToArray();
            // A later refresh with no checked rows must not turn a draft into Commit all.
            if (retained.Length != previous.Count && !string.IsNullOrWhiteSpace(message))
            {
                NeedsSelection = true;
                Invalidate();
            }
            return retained;
        }

        internal void SelectionChanged() => NeedsSelection = false;
        internal void Invalidate() => Review = null;

        internal void SetReview(LocalReview review, SetupCheck identity)
        {
            Review = review;
            SetIdentity(identity);
        }

        internal void RecheckIdentity(IReadOnlyList<SetupCheck> checks) =>
            SetIdentity(checks.FirstOrDefault(c => c.Name == GitSetup.CommitIdentityName));

        private void SetIdentity(SetupCheck identity) => IdentityIssue = identity == null
            ? "Check repository setup before committing." : identity.Status == SetupStatus.Blocked ? identity.Detail : null;
    }

    public sealed partial class ChangesWindow
    {
        private const int PageSize = 5000;
        private RepositoryState displayedState, stagedState;
        private LocalReview review, diffReview;
        private CommitDraft draft;
        private string[] stagedKeys = Array.Empty<string>();
        private CancellationTokenSource stagedRead, diffRead;
        private bool rebuilding, running, stagedAll;
        private int viewVersion, page;
        private string previewText;
        private VisualElement commitBox, confirmation, diffBox, pages, external;
        private TextField message, preview;
        private Label feedback, stagedNotice, confirmationPaths, diffTitle, pageNumber;
        private Button stage, unstage, revert, commit, apply;
        private DropdownField diffPath;

        private void CreateLocalActions(VisualElement parent)
        {
            commitBox = new VisualElement();
            parent.Add(commitBox);
            var actions = WorkspaceUI.Box(commitBox, "ugc-actions");
            actions.name = "pending-file-actions";
            Button ActionButton(LocalAction action, string tooltip)
            {
                var button = new Button(() => BeginReview(action)) { name = "review-" + action, tooltip = tooltip,
                    text = action == LocalAction.Revert ? "Revert…" : action.ToString() };
                actions.Add(button);
                return button;
            }
            stage = ActionButton(LocalAction.Stage, "Stage working changes in the checked groups");
            unstage = ActionButton(LocalAction.Unstage, "Unstage changes in the checked groups");
            revert = ActionButton(LocalAction.Revert, "Review unstaged edits and deletions to revert in the checked groups");
            WorkspaceUI.Cell(commitBox, "ugc-section", "Commit message");
            message = new TextField { multiline = true, name = "commit-message" };
            commitBox.Add(message);
            commit = new Button(() => ApplyReview(draft.Review)) { name = "review-Commit" };
            commitBox.Add(commit);
            stagedNotice = TextLabel();
            stagedNotice.name = "staged-notice";
            stagedNotice.AddToClassList("ugc-notice");
            commitBox.Add(stagedNotice);
            SetStagedNotice("");
            message.RegisterValueChangedCallback(_ => UpdateCommitButton());

            var detail = new ScrollView();
            parent.Add(detail);
            feedback = TextLabel();
            feedback.name = "local-result";
            feedback.AddToClassList("ugc-notice");
            detail.Add(feedback);
            confirmation = new VisualElement();
            detail.Add(confirmation);
            var buttons = WorkspaceUI.Box(confirmation, "ugc-actions");
            apply = new Button(() => ApplyReview(review)) { name = "apply-review" };
            buttons.Add(apply);
            buttons.Add(new Button(() => ClearReview("Review cancelled.")) { text = "Cancel", name = "cancel-review" });
            confirmationPaths = TextLabel();
            confirmation.Add(confirmationPaths);
            confirmation.style.display = DisplayStyle.None;
            CreateConflictPanel(detail);

            diffBox = new VisualElement();
            detail.Add(diffBox);
            diffTitle = WorkspaceUI.Cell(diffBox, "ugc-section");
            diffPath = new DropdownField { name = "review-diff-path", tooltip = "Choose a file to compare" };
            diffBox.Add(diffPath);
            diffPath.RegisterValueChangedCallback(_ => ReadDiff());
            preview = new TextField { name = "local-preview", multiline = true, isReadOnly = true };
            preview.AddToClassList("ugc-preview");
            preview.verticalScrollerVisibility = ScrollerVisibility.Auto;
            diffBox.Add(preview);
            pages = WorkspaceUI.Box(diffBox, "ugc-actions");
            pages.Add(new Button(() => ShowPage(page - 1)) { text = "Previous" });
            pageNumber = TextLabel();
            pages.Add(pageNumber);
            pages.Add(new Button(() => ShowPage(page + 1)) { text = "Next" });
            external = new ExternalDiffControl("review-external-diff", tool => RepositorySession.OpenExternalDiff(diffReview, diffPath.value, tool));
            diffBox.Add(external);
            diffBox.style.display = DisplayStyle.None;
            list.selectionChanged += _ => { if (!rebuilding && review != null) ClearReview(""); };
        }

        private void UpdateLocalActions(List<ChangeGroup> selected)
        {
            stage.SetEnabled(selected.Any(g => g.Members.Any(m => m.Unstaged || m.Untracked)));
            unstage.SetEnabled(selected.Any(g => g.Members.Any(m => m.Staged)));
            revert.SetEnabled(selected.Count > 0 && selected.All(g => g.CanRevert));
            var all = displayedState?.Groups.Where(g => g.Members.Any(m => m.Staged)).ToArray() ?? Array.Empty<ChangeGroup>();
            message.SetEnabled(all.Length > 0);
            message.textEdition.placeholder = all.Length == 0 ? "Check files and click Stage to write a commit message" : "Write a commit message…";
            if (draft.NeedsSelection)
            {
                stagedRead?.Cancel();
                stagedState = null;
                if (review == null) ShowDiff(null);
                commit.text = "Commit selected";
                commit.tooltip = "";
                SetStagedNotice("Selected files disappeared or were hidden. Select the files for this message again.");
                UpdateCommitButton();
                return;
            }
            bool commitAll = selected.Count == 0;
            var scope = commitAll ? all : selected.Where(g => g.Members.Any(m => m.Staged)).ToArray();
            commit.text = commitAll ? "Commit all staged (" + all.Length + ")" : "Commit selected (" + scope.Length + ")";
            var keys = scope.Select(g => g.Path).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            if (displayedState != stagedState || commitAll != stagedAll || !stagedKeys.SequenceEqual(keys))
            {
                stagedRead?.Cancel();
                stagedState = displayedState;
                stagedAll = commitAll;
                stagedKeys = keys;
                draft.Invalidate();
                commit.tooltip = "";
                SetStagedNotice("");
                if (review == null) ShowDiff(null);
                if (keys.Length > 0) ReadStaged(scope, keys, commitAll);
            }
            UpdateCommitButton();
        }

        private async void ReadStaged(ChangeGroup[] scope, string[] keys, bool commitAll)
        {
            var state = stagedState;
            using var request = new CancellationTokenSource();
            stagedRead = request;
            try
            {
                await Task.Delay(100, request.Token);
                var (snapshot, identity) = await RepositorySession.ReadStaged(keys, request.Token);
                request.Token.ThrowIfCancellationRequested();
                var expected = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in scope.SelectMany(g => g.Members).Where(p => p.Staged))
                {
                    expected.Add(member.Path);
                    if (member.XY[0] == 'R') expected.Add(member.OriginalPath);
                }
                if (state.Head != snapshot.Head || state.Branch != snapshot.Branch || !expected.SetEquals(snapshot.Paths) ||
                    (commitAll && snapshot.Before != snapshot.After))
                {
                    RepositorySession.Refresh();
                    throw new InvalidOperationException("Staged files changed. Refresh Pending Changes.");
                }
                draft.SetReview(snapshot, identity);
                if (review == null) ShowDiff(snapshot);
                ShowCommitEligibility();
            }
            catch (OperationCanceledException)
            {
                if (!request.IsCancellationRequested)
                {
                    stagedState = null;
                    rootVisualElement.schedule.Execute(UpdateSelection).StartingIn(120);
                }
            }
            catch (Exception ex) { if (!request.IsCancellationRequested) SetStagedNotice(ex.Message); }
            finally { if (stagedRead == request) stagedRead = null; }
        }

        private void SetStagedNotice(string notice)
        {
            stagedNotice.text = notice;
            stagedNotice.style.display = notice.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void ShowCommitEligibility()
        {
            string notice = draft.IdentityIssue ?? "";
            commit.tooltip = notice;
            SetStagedNotice(notice);
            UpdateCommitButton();
        }

        private void UpdateCommitButton() => commit.SetEnabled(draft.CanCommit && review == null && !running &&
            !string.IsNullOrWhiteSpace(message.value));

        private void CancelLocalReads()
        {
            stagedRead?.Cancel();
            diffRead?.Cancel();
        }

        private void ShowDiff(LocalReview snapshot)
        {
            diffRead?.Cancel();
            diffReview = snapshot;
            bool visible = snapshot != null && snapshot.Action != LocalAction.Delete;
            diffBox.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (!visible) return;
            diffTitle.text = snapshot.IsCommit ? "Staged diff" : "File diff";
            diffPath.choices = snapshot.Paths.ToList();
            diffPath.SetValueWithoutNotify(snapshot.Selection.Count == 1 ? snapshot.Paths[0] : "Choose a file…");
            ReadDiff();
        }

        private async void ReadDiff()
        {
            diffRead?.Cancel();
            bool hasPath = diffReview != null && diffReview.Paths.Contains(diffPath.value);
            preview.style.display = external.style.display = hasPath ? DisplayStyle.Flex : DisplayStyle.None;
            pages.style.display = DisplayStyle.None;
            if (!hasPath) return;
            using var request = new CancellationTokenSource();
            diffRead = request;
            preview.SetValueWithoutNotify("Reading diff…");
            try
            {
                string text = await RepositorySession.ReadFileDiff(diffReview, diffPath.value, request.Token);
                request.Token.ThrowIfCancellationRequested();
                previewText = text;
                ShowPage(0);
            }
            catch (OperationCanceledException)
            {
                if (!request.IsCancellationRequested)
                {
                    var snapshot = diffReview;
                    string path = diffPath.value;
                    rootVisualElement.schedule.Execute(() =>
                    {
                        if (diffReview == snapshot && diffPath.value == path && diffRead == null) ReadDiff();
                    }).StartingIn(120);
                }
            }
            catch (Exception ex) { if (!request.IsCancellationRequested) preview.SetValueWithoutNotify(ex.Message); }
            finally { if (diffRead == request) diffRead = null; }
        }

        private void ShowPage(int requested)
        {
            int last = Math.Max(0, (previewText.Length - 1) / PageSize);
            page = Math.Max(0, Math.Min(requested, last));
            int start = page * PageSize;
            preview.SetValueWithoutNotify(previewText.Substring(start, Math.Min(PageSize, previewText.Length - start)));
            pages.style.display = last > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            pageNumber.text = (page + 1) + " / " + (last + 1);
        }

        private void ClearReview(string notice)
        {
            review = null;
            commitBox.style.display = DisplayStyle.Flex;
            confirmation.style.display = DisplayStyle.None;
            feedback.text = notice;
            ShowDiff(draft.Review);
            UpdateCommitButton();
        }

        private void ReviewRow(ChangeGroup group, LocalAction action)
        {
            int index = groups.IndexOf(group);
            if (index < 0)
            {
                ClearReview("The list changed. Select the file again.");
                return;
            }
            list.SetSelection(index);
            if (action == LocalAction.CommitSelected) ClearReview("");
            else BeginReview(action, explicitReview: true);
        }

        private async void BeginReview(LocalAction action, bool explicitReview = false)
        {
            if (running || RepositorySession.Busy) return;
            int version = viewVersion;
            var keys = list.selectedItems.OfType<ChangeGroup>().Select(g => g.Path).ToArray();
            running = true;
            rootVisualElement.SetEnabled(false);
            try
            {
                var (result, outcome) = await RepositorySession.RunLocal(git =>
                {
                    var prepared = git.Review(action, keys, CancellationToken.None, includePatch: false);
                    bool direct = !explicitReview && !prepared.PartiallyStaged && (action == LocalAction.Stage || action == LocalAction.Unstage);
                    return (prepared, direct ? git.Apply(prepared, "", false, CancellationToken.None) : null);
                });
                if (version != viewVersion) return;
                if (outcome != null)
                {
                    stagedRead?.Cancel();
                    draft.Invalidate();
                    ClearReview(outcome);
                    return;
                }
                review = result;
                commitBox.style.display = DisplayStyle.None;
                confirmation.style.display = DisplayStyle.Flex;
                confirmationPaths.text = string.Join("\n", result.Paths);
                apply.text = action == LocalAction.Delete ? "Delete permanently" : action + " reviewed paths";
                feedback.text = action == LocalAction.Delete ? "Git has no staged copy of these files. Permanently delete them from disk?"
                    : action == LocalAction.Revert ? "Restore deleted files and discard unstaged edits to the listed files?"
                    : result.PartiallyStaged && action == LocalAction.Unstage ? "Unstage these files and keep their current working copies?"
                    : result.PartiallyStaged ? "Replace the staged versions with the current working copies?"
                    : "Review the selected changes.";
                ShowDiff(result);
            }
            catch (Exception ex) { if (version == viewVersion) ClearReview(ex.Message); }
            finally { if (version == viewVersion) { running = false; rootVisualElement.SetEnabled(true); UpdateCommitButton(); } }
        }

        private async void ApplyReview(LocalReview approved)
        {
            if (approved == null || running || RepositorySession.Busy) return;
            int version = viewVersion;
            string commitMessage = message.value;
            running = true;
            rootVisualElement.SetEnabled(false);
            try
            {
                string result = approved.Action == LocalAction.Revert ? await RepositorySession.Revert(approved)
                    : approved.Action == LocalAction.Delete ? await RepositorySession.DeleteUntracked(approved)
                    : await RepositorySession.RunLocal(git => git.Apply(approved, commitMessage, false, CancellationToken.None));
                if (version != viewVersion) return;
                if (approved.IsCommit) message.SetValueWithoutNotify("");
                stagedRead?.Cancel();
                draft.Invalidate();
                ClearReview(result);
            }
            catch (Exception ex)
            {
                if (version == viewVersion)
                {
                    stagedState = null;
                    draft.Invalidate();
                    ClearReview(ex.Message);
                }
            }
            finally
            {
                if (version == viewVersion)
                {
                    running = false;
                    rootVisualElement.SetEnabled(true);
                    UpdateSelection();
                }
            }
        }
    }
}
