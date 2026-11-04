using System;
using System.Collections.Generic;
using System.Linq;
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
        private Filter filter;
        private Label context, summary;
        private ListView list;
        private List<ChangeGroup> groups;

        [MenuItem("Window/Unity Git Control/Changes")]
        public static void Open() => GetWindow<ChangesWindow>("Unity Git Control");

        private void OnEnable()
        {
            RepositorySession.Open();
            RepositorySession.Changed += Render;
        }

        private void OnDisable()
        {
            viewVersion++;
            RepositorySession.Changed -= Render;
            RepositorySession.Close();
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            var tabs = new TabView();
            tabs.style.flexGrow = 1;
            rootVisualElement.Add(tabs);
            var changes = new Tab("Changes");
            tabs.Add(changes);
            CreateSyncTab(tabs);

            var toolbar = new Toolbar();
            toolbar.Add(new ToolbarButton(RepositorySession.Refresh) { text = "Refresh" });
            var filterField = new EnumField(filter) { tooltip = "Show groups containing a matching path" };
            filterField.RegisterValueChangedCallback(e =>
            {
                if (review != null) ClearReview("Filter changed. Start a fresh review.");
                filter = (Filter)e.newValue;
                Render();
            });
            toolbar.Add(filterField);
            changes.Add(toolbar);
            context = TextLabel();
            context.name = "repository";
            context.style.marginTop = 5;
            context.style.marginLeft = 6;
            summary = TextLabel();
            summary.name = "summary";
            summary.style.marginLeft = 6;
            summary.style.marginBottom = 4;
            changes.Add(context);
            changes.Add(summary);
            list = new ListView
            {
                name = "pending-changes",
                virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
                selectionType = SelectionType.Multiple,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                makeItem = () => new VisualElement(),
                bindItem = Bind
            };
            list.style.flexGrow = 1;
            changes.Add(list);
            CreateLocalActions(changes);
            Render();
        }

        private static Label TextLabel()
        {
            var label = new Label { enableRichText = false };
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        private void Render()
        {
            if (list == null) return;
            var state = RepositorySession.State;
            if (review != null && displayedState != state) ClearReview("Repository changed. Start a fresh review.");
            displayedState = state;
            var selected = list.selectedItems.OfType<ChangeGroup>().Select(g => g.Path).ToHashSet();
            context.text = state == null ? "Repository" : BranchLabel(state) + "   ·   " + state.Root;
            groups = state?.Groups.Where(g => g.Members.Any(Matches)).ToList() ?? new List<ChangeGroup>();
            summary.text = state == null ? RepositorySession.Error ?? "Reading repository…"
                : state.Groups.Count == 0 ? "Working tree clean"
                : groups.Count == 0 ? "No changes match this filter"
                : groups.Count + " of " + state.Groups.Count + " change groups";
            rebuilding = true;
            try
            {
                list.itemsSource = groups;
                list.RefreshItems();
                list.SetSelectionWithoutNotify(Enumerable.Range(0, groups.Count).Where(i => selected.Contains(groups[i].Path)));
            }
            finally { rebuilding = false; }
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

        private void Bind(VisualElement row, int index)
        {
            row.Clear();
            row.style.paddingLeft = 6;
            row.style.paddingTop = 3;
            row.style.paddingBottom = 3;
            var group = groups[index];
            var title = TextLabel();
            title.text = group.Members.Count == 1 ? group.Members[0].Path : group.Path;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            row.Add(title);
            foreach (var member in group.Members)
            {
                var detail = TextLabel();
                detail.style.marginLeft = 8;
                string kind = member.Path != group.Path ? "Metadata" : "File";
                detail.text = kind + "   ·   " + Describe(member);
                if (member.OriginalPath != null)
                    detail.text += "   ·   " + member.OriginalPath + " → " + member.Path;
                detail.tooltip = member.Path + "   [" + member.XY + "]";
                row.Add(detail);
            }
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
