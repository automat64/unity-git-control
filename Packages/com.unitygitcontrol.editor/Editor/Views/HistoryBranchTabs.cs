using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;
using UnityGitControl.Core;
using UnityGitControl.GitCli;

namespace UnityGitControl.Editor
{
    internal sealed class HistoryBranchTabs
    {
        private readonly TabView tabs;
        private readonly Tab history = new Tab("History") { name = "history-tab" };
        private readonly Tab branches = new Tab("Branches") { name = "branches-tab" };
        private readonly Label branchContext = Label("branch-context"), branchResult = Label("branch-result");
        private readonly Label historyContext = Label("history-context"), historyResult = Label("history-result");
        private readonly ListView refs = List("branch-list"), commits = List("commit-list"), paths = List("history-paths");
        private readonly TextField patch = new TextField { name = "history-diff", multiline = true, isReadOnly = true };
        private readonly Button switchButton, viewBranch, older, newer, inspectCommit, showDiff;
        private readonly ExternalDiffControl externalDiff;
        private BranchSnapshot snapshot;
        private readonly ToolbarSearchField commitSearch, branchSearch;
        private readonly DropdownField period;
        private string commitQuery = "";
        private DateTimeOffset? since;
        private string historyRef, tip, root, path, parent;
        private HistoryCommit inspected;
        private int offset;
        private bool running, hasOlder;
        private Tab loadedTab;

        internal HistoryBranchTabs(TabView tabs)
        {
            this.tabs = tabs;
            tabs.Add(history);
            tabs.Add(branches);
            var h = WorkspaceUI.Box(history, "ugc-main");
            var scope = Row(h);
            Button(scope, "Current HEAD", "history-head", () => Act(history, () => OpenHistory(null, null)));
            Button(scope, "Selected asset", "history-asset", () => Act(history, () => AssetHistory(false)));
            Button(scope, "Selected metadata", "history-meta", () => Act(history, () => AssetHistory(true)));
            Button(scope, "Refresh", "history-refresh", () => Act(history, () => OpenHistory(historyRef, path)));
            h.Add(historyContext);
            var filters = Row(h);
            period = new DropdownField(new List<string> { "All time", "Last 7 days", "Last 30 days", "Last 90 days" }, 0) { name = "history-period" };
            filters.Add(period);
            commitSearch = WorkspaceUI.Search(filters, "commit-search", "Find commit message");
            Button(filters, "Search", "search-history", ApplyQuery);
            commitSearch.RegisterCallback<KeyDownEvent>(e => { if (e.keyCode == UnityEngine.KeyCode.Return) ApplyQuery(); });
            period.RegisterValueChangedCallback(_ => ApplyQuery());
            WorkspaceUI.Header(h, ("Commit message", "ugc-primary"), ("Author", "ugc-author"), ("Date", "ugc-date"), ("Commit", "ugc-id"));
            ConfigureTable(commits, new[] { "ugc-primary", "ugc-author", "ugc-date", "ugc-id" }, item =>
            {
                var c = (HistoryCommit)item;
                return new[] { c.Subject, c.Author, c.Date.Length >= 10 ? c.Date.Substring(0, 10) : c.Date, c.Id.Substring(0, 8) };
            });
            h.Add(commits);
            var pages = Row(h);
            newer = Button(pages, "Newer", "history-newer", () => Act(history, () => ReadPage(offset - GitHistory.PageSize)));
            older = Button(pages, "Older", "history-older", () => Act(history, () => ReadPage(offset + GitHistory.PageSize)));
            inspectCommit = Button(pages, "Inspect commit", "history-inspect", () => Act(history, ReadCommit));
            var detail = new Foldout { text = "Changed paths and diff", name = "history-details", value = false };
            h.Add(detail);
            var detailScroll = new ScrollView();
            detailScroll.AddToClassList("ugc-history-detail");
            detail.Add(detailScroll);
            detailScroll.Add(paths);
            showDiff = Button(detailScroll, "Show file diff", "history-show-diff", () => Act(history, ReadDiff));
            externalDiff = new ExternalDiffControl("history-external-diff", tool =>
                RepositorySession.OpenExternalDiff(root, parent, inspected.Id, (HistoryPath)paths.selectedItem, tool));
            detailScroll.Add(externalDiff);
            patch.style.minHeight = 90;
            detailScroll.Add(patch);
            h.Add(historyResult);
            var b = WorkspaceUI.Box(branches, "ugc-main");
            var branchTools = Row(b);
            Button(branchTools, "Refresh branches", "branch-refresh", () => Act(branches, ReadBranches));
            b.Add(branchContext);
            branchSearch = WorkspaceUI.Search(branchTools, "branch-search", "Filter branches");
            branchSearch.RegisterValueChangedCallback(_ => FilterBranches());
            WorkspaceUI.Header(b, ("Branch name", "ugc-primary"), ("Location", "ugc-author"), ("State", "ugc-date"), ("Tip", "ugc-id"));
            ConfigureTable(refs, new[] { "ugc-primary", "ugc-author", "ugc-date", "ugc-id" }, item =>
            {
                var r = (BranchRef)item;
                bool current = r.IsLocal && r.Name == snapshot?.Local.Branch;
                string name = r.Name + (r.SymbolicTarget.Length == 0 ? "" : " → " + r.SymbolicTarget.Replace("refs/remotes/", "").Replace("refs/heads/", ""));
                return new[] { name, r.IsLocal ? "Local" : "Remote", current ? "Current" : r.InWorktree ? "In use" : r.SymbolicTarget.Length > 0 ? "Default" : "", r.Tip.Substring(0, 8) };
            });
            b.Add(refs);
            var actions = Row(b);
            viewBranch = Button(actions, "View history", "branch-history", () => Act(history, async () =>
            {
                var selected = (BranchRef)refs.selectedItem;
                tabs.activeTab = history;
                await OpenHistory(selected.FullName, null);
            }));
            switchButton = Button(actions, "Switch to selected local branch", "branch-switch", () => Act(branches, Switch));
            b.Add(branchResult);

            commits.itemsChosen += _ => Act(history, ReadCommit);
            paths.itemsChosen += _ => Act(history, ReadDiff);
            commits.selectionChanged += _ => { ClearDetails(); Controls(); };
            paths.selectionChanged += _ => { patch.value = ""; Controls(); };
            refs.selectionChanged += _ => Controls();
            Controls();
            tabs.schedule.Execute(() =>
            {
                var active = tabs.activeTab;
                if (active == loadedTab || running || RepositorySession.Busy) return;
                if (active == branches) Act(branches, ReadBranches);
                else if (active == history && (tip == null || historyRef == null))
                    Act(history, () => OpenHistory(historyRef, path));
                loadedTab = active;
            }).Every(200);
        }

        private static Label Label(string name)
        {
            var label = new Label { name = name, enableRichText = false };
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        private static VisualElement Row(VisualElement container)
        {
            var row = new VisualElement();
            row.AddToClassList("ugc-actions");
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexWrap = Wrap.Wrap;
            container.Add(row);
            return row;
        }

        private static Button Button(VisualElement row, string text, string id, Action action)
        {
            var button = new Button(action) { text = text, name = id };
            row.Add(button);
            return button;
        }

        private static ListView List(string name)
        {
            var list = new ListView { name = name, fixedItemHeight = 22, selectionType = SelectionType.Single,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly, makeItem = () => Label("") };
            list.bindItem = (element, i) =>
            {
                var label = (Label)element;
                label.style.whiteSpace = WhiteSpace.NoWrap;
                label.text = list.itemsSource[i].ToString();
                label.tooltip = label.text;
            };
            list.AddToClassList(name == "history-paths" ? "ugc-path-list" : "ugc-fill-list");
            return list;
        }

        private static void ConfigureTable(ListView list, string[] columns, Func<object, string[]> values)
        {
            list.makeItem = () =>
            {
                var row = new VisualElement();
                row.AddToClassList("ugc-table-row");
                foreach (string column in columns) WorkspaceUI.Cell(row, column);
                return row;
            };
            list.bindItem = (row, i) =>
            {
                var data = list.itemsSource[i];
                var cells = values(data);
                for (int j = 0; j < cells.Length; j++) ((Label)row[j]).text = cells[j];
                row.tooltip = data.ToString();
            };
        }

        private void ApplyQuery()
        {
            if (running) return;
            commitQuery = commitSearch.value ?? "";
            int[] days = { 0, 7, 30, 90 };
            since = period.index <= 0 ? (DateTimeOffset?)null : DateTimeOffset.UtcNow.AddDays(-days[period.index]);
            Act(history, () => OpenHistory(historyRef, path));
        }

        internal void ShowPath(string file)
        {
            if (running) return;
            tabs.activeTab = history;
            commitSearch.SetValueWithoutNotify("");
            commitQuery = "";
            period.SetValueWithoutNotify("All time");
            since = null;
            Act(history, () => OpenHistory(null, file));
        }

        private void FilterBranches()
        {
            if (snapshot == null) return;
            string query = branchSearch.value ?? "";
            Fill(refs, snapshot.Refs.Where(r => r.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList());
            Controls();
        }

        private static void Fill(ListView list, IList rows)
        {
            list.ClearSelection();
            list.itemsSource = rows;
            list.RefreshItems();
        }

        private void Controls()
        {
            var selected = refs.selectedItem as BranchRef;
            viewBranch.SetEnabled(selected != null);
            switchButton.SetEnabled(selected != null && selected.IsLocal && !selected.InWorktree &&
                selected.SymbolicTarget.Length == 0 && snapshot?.Local.Head != "(initial)");
            newer.SetEnabled(offset > 0);
            older.SetEnabled(hasOlder);
            inspectCommit.SetEnabled(commits.selectedItem != null);
            showDiff.SetEnabled(inspected != null && paths.selectedItem != null);
            externalDiff.SetEnabled(showDiff.enabledSelf);
        }

        private async void Act(Tab tab, Func<Task> action)
        {
            if (running) return;
            loadedTab = tab;
            running = true;
            branches.SetEnabled(false);
            history.SetEnabled(false);
            var status = tab == history ? historyResult : branchResult;
            status.text = "Reading repository…";
            try
            {
                await action();
                if (status.text == "Reading repository…") status.text = "";
            }
            catch (Exception ex) { status.text = ex.Message; }
            finally
            {
                running = false;
                branches.SetEnabled(true);
                history.SetEnabled(true);
                Controls();
            }
        }

        private async Task ReadBranches()
        {
            snapshot = null;
            Fill(refs, null);
            branchContext.text = "";
            snapshot = await RepositorySession.Browse(g => g.Branches());
            var local = snapshot.Local;
            branchContext.text = local.Head == "(initial)" ? "Unborn branch " + local.Branch + " · no commits"
                : (local.Branch == "(detached)" ? "Detached HEAD" : "Current branch " + local.Branch) + " at " + local.Head.Substring(0, 8);
            FilterBranches();
        }

        private async Task Switch()
        {
            var selected = (BranchRef)refs.selectedItem;
            try { branchResult.text = await RepositorySession.SwitchBranch(snapshot, selected); }
            finally { await ReadBranches(); }
        }

        private async Task AssetHistory(bool meta)
        {
            string selected = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (string.IsNullOrEmpty(selected)) throw new IOException("Select an asset in the Project window.");
            if (AssetDatabase.IsValidFolder(selected) && !meta) throw new IOException("Choose Selected metadata for a Unity folder.");
            var local = (await RepositorySession.Browse(g => g.Branches())).Local;
            string absolute = Path.GetFullPath(selected);
            if (selected.StartsWith("Packages/", StringComparison.Ordinal))
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(selected);
                if (package == null) throw new IOException("Cannot resolve the selected package on disk.");
                absolute = Path.GetFullPath(Path.Combine(package.resolvedPath, selected.Substring(package.assetPath.Length).TrimStart('/')));
                if (absolute.StartsWith(Path.GetFullPath("Library") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("This package is in the Unity cache. Open its source worktree for history.");
            }
            string prefix = Path.GetFullPath(local.Root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (!absolute.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("The selected asset is outside this worktree.");
            await OpenHistory(historyRef, absolute.Substring(prefix.Length).Replace('\\', '/') + (meta ? ".meta" : ""));
        }

        private async Task OpenHistory(string fullRef, string file)
        {
            var branchesNow = await RepositorySession.Browse(g => g.Branches());
            var local = branchesNow.Local;
            root = local.Root;
            path = file;
            historyRef = fullRef;
            offset = 0;
            hasOlder = false;
            tip = null;
            Fill(commits, null);
            ClearDetails();
            historyContext.text = "";
            if (fullRef == null && local.Head == "(initial)")
            {
                historyContext.text = "Unborn branch " + local.Branch + " · no commits";
                return;
            }
            tip = fullRef == null ? local.Head : branchesNow.Refs.FirstOrDefault(r => r.FullName == fullRef)?.Tip;
            if (tip == null) throw new IOException("The selected ref no longer exists. Choose Current HEAD or another branch.");
            await ReadPage(0);
        }

        private async Task ReadPage(int start)
        {
            var rows = await RepositorySession.Browse(g => g.Page(root, tip, path, start, commitQuery, since));
            offset = start;
            hasOlder = rows.Count > GitHistory.PageSize;
            if (hasOlder) rows.RemoveAt(GitHistory.PageSize);
            ClearDetails();
            Fill(commits, rows);
            historyContext.text = (historyRef ?? "HEAD") + " at " + tip.Substring(0, 8) + " · " + (path ?? "All paths") +
                (rows.Count == 0 ? " · no commits" : " · commits " + (start + 1) + "–" + (start + rows.Count));
        }

        private void ClearDetails()
        {
            inspected = null;
            parent = null;
            Fill(paths, null);
            patch.value = "";
        }

        private async Task ReadCommit()
        {
            var commit = (HistoryCommit)commits.selectedItem;
            var result = await RepositorySession.Browse(g => g.Changes(root, commit.Id));
            parent = result.parent;
            inspected = commit;
            history.Q<Foldout>("history-details").value = true;
            Fill(paths, result.paths);
            patch.value = "";
            historyResult.text = commit.Id + (parent == null ? " · root commit" : " · compared with first parent " + parent.Substring(0, 8)) +
                " · " + result.paths.Count + " changed paths";
        }

        private async Task ReadDiff()
        {
            var file = (HistoryPath)paths.selectedItem;
            patch.value = await RepositorySession.Browse(g => g.Diff(root, parent, inspected.Id, file));
            historyResult.text = inspected.Id.Substring(0, 8) + " · " + file;
        }
    }
}
