using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using UnityGitControl.Core;

namespace UnityGitControl.Editor
{
    public sealed partial class ChangesWindow : EditorWindow
    {
        private enum Filter { All, Staged, Unstaged, Untracked, Conflicts }
        [SerializeField] private string activeTabName;
        private Filter filter;
        private Label context, summary, rootName, emptyTitle, emptyHint;
        private VisualElement empty;
        private Toggle selectVisible;
        private ToolbarSearchField pathSearch;
        private HistoryBranchTabs browser;
        private Action recheckSetup;
        private ListView list;
        private List<ChangeGroup> groups;
        private readonly Dictionary<string, int> sectionCounts = new Dictionary<string, int>();

        [MenuItem("Window/Unity Git Control/Changes")]
        public static void Open() => GetWindow<ChangesWindow>("Unity Git Control");

        internal static bool HasCommitDraft() => Resources.FindObjectsOfTypeAll<ChangesWindow>()
            .Any(window => !string.IsNullOrWhiteSpace(window.message?.value));

        private void OnEnable()
        {
            RepositorySession.Open();
            RepositorySession.Changed += Render;
        }

        private void OnDisable()
        {
            viewVersion++;
            CancelLocalReads();
            RepositorySession.Changed -= Render;
            RepositorySession.Close();
        }

        public void CreateGUI()
        {
            viewVersion++;
            CancelLocalReads();
            stagedState = null;
            draft = new CommitDraft();
            review = diffReview = null;
            running = false;
            rootVisualElement.Clear();
            var root = rootVisualElement;
            root.SetEnabled(true);
            root.AddToClassList("ugc-workspace");
            root.EnableInClassList("ugc-light", !EditorGUIUtility.isProSkin);
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>("Packages/com.unitygitcontrol.editor/Editor/Views/Workspace.uss");
            if (sheet != null && !root.styleSheets.Contains(sheet)) root.styleSheets.Add(sheet);
            var header = WorkspaceUI.Box(root, "ugc-repository");
            WorkspaceUI.Cell(header, "ugc-mark", "GIT");
            context = WorkspaceUI.Cell(header, "ugc-primary");
            context.name = "repository";
            rootName = WorkspaceUI.Cell(header, "ugc-root-name");
            var updates = new PackageUpdateBanner(PackageUpdates.Shared);
            root.Add(updates);
            if (!Application.isBatchMode)
                updates.schedule.Execute(() => _ = PackageUpdates.Shared.Check(false, DateTime.UtcNow)).Every(60000);
            CreateSetupPanel(root);
            var tabs = new TabView();
            tabs.style.flexGrow = 1;
            rootVisualElement.Add(tabs);
            var changes = new Tab("Pending Changes") { name = "changes-tab" };
            tabs.Add(changes);
            CreateSyncTab(tabs);
            browser = new HistoryBranchTabs(tabs);
            CreateLocks(tabs);
            foreach (var tab in tabs.Query<Tab>().ToList())
                tab.tabHeader.Insert(0, WorkspaceUI.NavIcon(tab.name));

            void Layout(float width)
            {
                tabs.EnableInClassList(TabView.verticalUssClassName, width >= 780);
                root.EnableInClassList("ugc-compact", width < 780);
                root.EnableInClassList("ugc-small", width < 560);
            }
            Layout(position.width);
            tabs.RegisterCallback<GeometryChangedEvent>(e => Layout(e.newRect.width));

            var body = WorkspaceUI.Box(changes, "ugc-split");
            var files = WorkspaceUI.Box(body, "ugc-main");
            var inspector = new VisualElement { name = "change-inspector" };
            inspector.AddToClassList("ugc-inspector");
            body.Add(inspector);

            var toolbar = new Toolbar();
            toolbar.AddToClassList("ugc-toolbar");
            toolbar.Add(new ToolbarButton(() =>
            {
                stagedState = null;
                UpdateSelection();
                RepositorySession.Refresh();
                recheckSetup();
            }) { name = "refresh-changes", text = "Refresh" });
            var filterField = new EnumField(filter) { tooltip = "Show groups containing a matching path" };
            filterField.RegisterValueChangedCallback(e =>
            {
                if (review != null) ClearReview("Filter changed. Start a fresh review.");
                filter = (Filter)e.newValue;
                Render();
            });
            toolbar.Add(filterField);
            files.Add(toolbar);
            pathSearch = WorkspaceUI.Search(toolbar, "change-search", "Filter paths");
            pathSearch.RegisterValueChangedCallback(_ =>
            {
                if (review != null) ClearReview("Filter changed. Start a fresh review.");
                Render();
            });
            var columns = WorkspaceUI.Box(files, "ugc-columns");
            selectVisible = new Toggle { name = "select-visible", tooltip = "Select or clear all visible groups" };
            selectVisible.AddToClassList("ugc-check");
            columns.Add(selectVisible);
            WorkspaceUI.Cell(columns, "ugc-primary", "Item");
            WorkspaceUI.Cell(columns, "ugc-status", "Git status");
            list = new ListView
            {
                name = "pending-changes",
                virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight, fixedItemHeight = 25,
                selectionType = SelectionType.Multiple,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                makeItem = MakeChangeRow,
                bindItem = Bind
            };
            list.style.flexGrow = 1;
            files.Add(list);
            empty = WorkspaceUI.Box(files, "ugc-empty");
            emptyTitle = WorkspaceUI.Cell(empty, "ugc-empty-title");
            emptyHint = TextLabel();
            empty.Add(emptyHint);
            summary = WorkspaceUI.Cell(files, "ugc-footer");
            summary.name = "summary";
            CreateLocalActions(inspector);
            selectVisible.RegisterValueChangedCallback(e =>
            {
                if (e.newValue) list.SetSelection(Enumerable.Range(0, groups.Count));
                else list.ClearSelection();
            });
            list.selectionChanged += _ =>
            {
                if (rebuilding) return;
                draft.SelectionChanged();
                UpdateSelection();
            };
            if (!string.IsNullOrEmpty(activeTabName) && tabs.Q<Tab>(activeTabName) is Tab previous)
                tabs.activeTab = previous;
            tabs.activeTab.tabHeader.AddToClassList("ugc-active");
            tabs.activeTabChanged += (previousTab, tab) =>
            {
                previousTab?.tabHeader.RemoveFromClassList("ugc-active");
                tab.tabHeader.AddToClassList("ugc-active");
                activeTabName = tab.name;
            };
            Render();
        }

        private static Label TextLabel()
        {
            var label = new Label { enableRichText = false };
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        private void CreateSetupPanel(VisualElement root)
        {
            var foldout = new Foldout { name = "repository-setup", text = "Repository setup", value = false };
            root.Add(foldout);
            var scroll = new ScrollView();
            scroll.style.maxHeight = 150;
            foldout.Add(scroll);
            var details = TextLabel();
            details.name = "setup-details";
            scroll.Add(details);
            var retry = new Button { text = "Recheck setup", name = "recheck-setup" };
            foldout.Add(retry);
            int version = viewVersion;
            bool current() => version == viewVersion && foldout.parent == root;
            async void Check()
            {
                if (!retry.enabledSelf) return;
                retry.SetEnabled(false);
                foldout.text = "Repository setup · Checking…";
                try
                {
                    var checks = await RepositorySession.ReadSetup();
                    if (!current()) return;
                    var issues = checks.Where(c => c.Status != SetupStatus.Ready).Select(c => c.Name).ToArray();
                    foldout.text = issues.Length == 0 ? "Repository setup · Ready" : "Repository setup · Review " + string.Join(", ", issues);
                    details.text = string.Join("\n", checks.Select(c => c.Name + " — " + c.Detail));
                    if (checks.Any(c => c.Status == SetupStatus.Blocked)) foldout.value = true;
                    if (draft.Review != null)
                    {
                        draft.RecheckIdentity(checks);
                        ShowCommitEligibility();
                    }
                }
                catch (OperationCanceledException)
                {
                    if (current()) foldout.text = "Repository setup · Recheck after the Git operation";
                }
                catch (Exception ex)
                {
                    if (current()) { foldout.text = "Repository setup · Could not check"; details.text = ex.Message; foldout.value = true; }
                }
                finally { if (current()) retry.SetEnabled(true); }
            }
            recheckSetup = Check;
            retry.clicked += Check;
            Check();
        }

        private void Render()
        {
            if (list == null) return;
            var state = RepositorySession.State;
            if (review != null && displayedState != state) ClearReview("Repository changed. Start a fresh review.");
            displayedState = state;
            var selected = list.selectedItems.OfType<ChangeGroup>().Select(g => g.Path).ToHashSet();
            context.text = state == null ? "Repository" : BranchLabel(state);
            rootName.text = state == null ? "" : Path.GetFileName(state.Root);
            rootName.tooltip = state?.Root;
            string search = pathSearch.value ?? "";
            groups = state?.Groups.Where(g => g.Members.Any(Matches) && g.Members.Any(m =>
                m.Path.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.OriginalPath?.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)).OrderBy(SectionOrder).ToList() ?? new List<ChangeGroup>();
            sectionCounts.Clear();
            foreach (var section in groups.GroupBy(Section)) sectionCounts.Add(section.Key, section.Count());
            summary.text = state == null ? RepositorySession.Error ?? "Reading repository…"
                : state.Groups.Count == 0 ? "Working tree clean"
                : groups.Count == 0 ? "No changes match this filter"
                : groups.Count + " of " + state.Groups.Count + " change groups";
            bool noRows = groups.Count == 0;
            empty.style.display = noRows ? DisplayStyle.Flex : DisplayStyle.None;
            list.style.display = noRows ? DisplayStyle.None : DisplayStyle.Flex;
            emptyTitle.text = state == null ? "Repository status" : state.Groups.Count == 0 ? "Working tree clean" : "No matching files";
            emptyHint.text = state == null ? summary.text : state.Groups.Count == 0 ? "Saved file changes will appear here." : "Change the status filter or search text.";
            rebuilding = true;
            try
            {
                list.itemsSource = groups;
                list.RefreshItems();
                list.SetSelectionWithoutNotify(draft.RestoreSelection(selected, groups, message.value));
            }
            finally { rebuilding = false; }
            UpdateSelection();
        }

        private static string BranchLabel(RepositoryState state)
        {
            string branch = state.Branch == "(detached)" ? "Detached HEAD " + state.Head.Substring(0, 7)
                : state.Branch;
            if (state.Head == "(initial)") branch += " · No commits yet";
            if (state.Upstream != null) branch += " → " + state.Upstream;
            if (state.Operation != null) branch += " · " + state.Operation + " in progress";
            return branch;
        }

        private bool Matches(ChangedPath path)
        {
            switch (filter)
            {
                case Filter.Staged: return path.Staged;
                case Filter.Unstaged: return path.Unstaged;
                case Filter.Untracked: return path.Untracked;
                case Filter.Conflicts: return path.Conflict;
                default: return true;
            }
        }

        private static int SectionOrder(ChangeGroup group)
        {
            if (group.Members.Any(m => m.Conflict)) return 0;
            if (group.Members.Any(m => m.Staged)) return 1;
            return group.Members.All(m => m.Untracked) ? 3 : 2;
        }

        private static readonly string[] SectionNames = { "Conflicts", "Staged changes", "Working tree changes", "Untracked files" };
        private static string Section(ChangeGroup group) => SectionNames[SectionOrder(group)];

        private VisualElement MakeChangeRow()
        {
            var row = new VisualElement();
            var heading = WorkspaceUI.Cell(row, "ugc-group-heading");
            heading.RegisterCallback<PointerDownEvent>(e => e.StopPropagation());
            heading.RegisterCallback<PointerUpEvent>(e => e.StopPropagation());
            var cells = WorkspaceUI.Box(row, "ugc-table-row");
            var check = new Toggle { tooltip = "Include this group in the selection" };
            check.AddToClassList("ugc-check");
            cells.Add(check);
            check.RegisterValueChangedCallback(e =>
            {
                int index = groups.IndexOf((ChangeGroup)row.userData);
                if (index < 0) return;
                if (e.newValue) list.AddToSelection(index);
                else list.RemoveFromSelection(index);
            });
            var icon = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            icon.AddToClassList("ugc-file-icon");
            cells.Add(icon);
            WorkspaceUI.Cell(cells, "ugc-primary");
            WorkspaceUI.Cell(cells, "ugc-status");
            row.AddManipulator(new ContextualMenuManipulator(e =>
            {
                var group = row.userData as ChangeGroup;
                if (group == null) return;
                string path = group.DisplayPath;
                if (group.IsUntracked)
                    e.menu.AppendAction("Delete permanently…", _ => ReviewRow(group, LocalAction.Delete));
                if (group.Members.Any(m => m.Unstaged || m.Untracked))
                    e.menu.AppendAction("Review working changes…", _ => ReviewRow(group, LocalAction.Stage));
                if (group.Members.Any(m => m.Staged))
                    e.menu.AppendAction("Review staged changes", _ => ReviewRow(group, LocalAction.CommitSelected));
                e.menu.AppendAction("Revert…", _ =>
                {
                    ReviewRow(group, LocalAction.Revert);
                }, group.CanRevert ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                e.menu.AppendAction("View history", _ => browser.ShowPath(path));
                if (group.Members.Count > 1)
                    e.menu.AppendAction("View metadata history", _ => browser.ShowPath(group.Path + ".meta"));
                e.menu.AppendSeparator();
                e.menu.AppendAction("Copy repository-relative path", _ => EditorGUIUtility.systemCopyBuffer = path);
                e.menu.AppendAction("Copy full path", _ => EditorGUIUtility.systemCopyBuffer = Path.GetFullPath(Path.Combine(displayedState.Root, path)));
            }));
            return row;
        }

        private void Bind(VisualElement row, int index)
        {
            var group = groups[index];
            row.userData = group;
            string section = Section(group);
            var heading = row.Q<Label>(className: "ugc-group-heading");
            heading.style.display = index == 0 || Section(groups[index - 1]) != section ? DisplayStyle.Flex : DisplayStyle.None;
            heading.text = section + "  (" + sectionCounts[section] + ")";
            var check = row.Q<Toggle>();
            check.userData = group;
            check.SetValueWithoutNotify(list.selectedIndices.Contains(index));
            var item = row.Q<Label>(className: "ugc-primary");
            string prefix = displayedState.ProjectPrefix;
            string assetPath = group.Path.StartsWith(prefix, StringComparison.Ordinal) ? group.Path.Substring(prefix.Length) : "";
            var texture = assetPath.StartsWith("Assets/", StringComparison.Ordinal) || assetPath.StartsWith("Packages/", StringComparison.Ordinal)
                ? AssetDatabase.GetCachedIcon(assetPath) : null;
            row.Q<Image>().image = texture != null ? texture : EditorGUIUtility.FindTexture("DefaultAsset Icon");
            string path = group.DisplayPath;
            item.text = (path.StartsWith(prefix, StringComparison.Ordinal) ? path.Substring(prefix.Length) : path)
                + (group.Members.Count > 1 ? "  +meta" : "");
            row.tooltip = string.Join("\n", group.Members.Select(m => m.Path + "   " + Describe(m)));
            bool conflict = group.Members.Any(m => m.Conflict);
            bool staged = group.Members.Any(m => m.Staged);
            bool changed = group.Members.Any(m => m.Unstaged || m.Untracked);
            var status = row.Q<Label>(className: "ugc-status");
            status.text = conflict ? "Conflict" : staged && changed ? "Staged + modified" : staged ? "Staged" :
                group.Members.All(m => m.Untracked) ? "Untracked" : group.Members.Any(m => m.Unstaged) ? StatusName(group.Members.First(m => m.Unstaged).XY[1]) : "Changed";
            status.EnableInClassList("ugc-staged", staged && !conflict);
            status.EnableInClassList("ugc-conflict", conflict);
        }

        private void UpdateSelection()
        {
            var selected = list.selectedItems.OfType<ChangeGroup>().ToList();
            var keys = selected.Select(g => g.Path).ToHashSet();
            list.Query<Toggle>().ForEach(t =>
            {
                if (t.userData is ChangeGroup g) t.SetValueWithoutNotify(keys.Contains(g.Path));
            });
            var members = selected.SelectMany(g => g.Members);
            SetConflictPaths(members.Where(m => m.Conflict).Select(m => m.Path).ToList());
            UpdateLocalActions(selected);
            selectVisible.SetEnabled(groups?.Count > 0);
            selectVisible.SetValueWithoutNotify(selected.Count > 0 && selected.Count == groups?.Count);
            selectVisible.showMixedValue = selected.Count > 0 && selected.Count < groups?.Count;
        }

        private static string Describe(ChangedPath path)
        {
            if (path.Conflict) return "Conflict (" + path.XY + ")";
            if (path.Untracked) return "Untracked";
            string staged = path.Staged ? "Staged: " + StatusName(path.XY[0]) : "";
            string unstaged = path.Unstaged ? "Unstaged: " + StatusName(path.XY[1]) : "";
            string result = staged + (path.Staged && path.Unstaged ? "   ·   " : "") + unstaged;
            if (path.Submodule?.StartsWith("S", StringComparison.Ordinal) == true) result += "   ·   Submodule";
            return result;
        }

        private static string StatusName(char status)
        {
            switch (status)
            {
                case 'M': return "modified";
                case 'A': return "added";
                case 'D': return "deleted";
                case 'R': return "renamed";
                case 'C': return "copied";
                case 'T': return "type changed";
                default: return status.ToString();
            }
        }
    }
}
