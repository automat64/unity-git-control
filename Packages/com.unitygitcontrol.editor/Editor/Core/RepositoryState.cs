using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityGitControl.Core
{
    public sealed class ChangedPath
    {
        public readonly string Path, OriginalPath, XY, Submodule, IndexMode;
        public readonly bool Conflict;

        public ChangedPath(string path, string xy, bool conflict, string originalPath, string submodule, string indexMode = null)
        {
            Path = path;
            XY = xy;
            Conflict = conflict;
            OriginalPath = originalPath;
            Submodule = submodule;
            IndexMode = indexMode;
        }

        public bool Untracked => XY == "??";
        public bool Staged => !Conflict && !Untracked && XY[0] != '.';
        public bool Unstaged => !Conflict && !Untracked && XY[1] != '.';
        public bool CanRevert => Unstaged && (XY[1] == 'M' || XY[1] == 'D') && (IndexMode == "100644" || IndexMode == "100755");
    }

    public sealed class ChangeGroup
    {
        public readonly string Path;
        public readonly IReadOnlyList<ChangedPath> Members;
        public string DisplayPath => Members.Count == 1 ? Members[0].Path : Path;
        public bool IsUntracked => Members.All(p => p.Untracked && !p.Path.EndsWith("/", StringComparison.Ordinal));
        public bool CanRevert => Members.Any(p => p.CanRevert) &&
            Members.All(p => p.CanRevert || (p.Staged && !p.Unstaged && p.XY[0] != 'D'));

        internal ChangeGroup(string path, IEnumerable<ChangedPath> members)
        {
            Path = path;
            Members = Array.AsReadOnly(members.OrderBy(p => p.Path, StringComparer.Ordinal).ToArray());
        }
    }

    public sealed class RepositoryState
    {
        public readonly string Root, ProjectPrefix, Branch, Head, Upstream, Operation;
        public readonly IReadOnlyList<ChangeGroup> Groups;

        public RepositoryState(string root, string projectPrefix, string branch, string head, string upstream,
            string operation, IEnumerable<ChangedPath> paths)
        {
            Root = root;
            ProjectPrefix = projectPrefix;
            Branch = branch;
            Head = head;
            Upstream = upstream;
            Operation = operation;
            Groups = Array.AsReadOnly(paths.GroupBy(p => GroupPath(p.Path), StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new ChangeGroup(g.Key, g)).ToArray());
        }

        public (ChangeGroup first, ChangeGroup second)? FindSplitStagedMove(ISet<string> selection)
        {
            // Git can report one half of a Unity move as a rename and the other as
            // a deletion and addition. Match the rows that remove the original pair.
            var removals = new Dictionary<string, ChangeGroup>(StringComparer.Ordinal);
            foreach (var group in Groups)
            {
                foreach (var member in group.Members)
                {
                    if (!member.Staged) continue;
                    string source = member.XY[0] == 'R' ? member.OriginalPath : member.XY[0] == 'D' ? member.Path : null;
                    if (source == null) continue;
                    string key = GroupPath(source);
                    if (removals.TryGetValue(key, out var other) && selection.Contains(other.Path) != selection.Contains(group.Path))
                        return (other, group);
                    removals[key] = group;
                }
            }
            return null;
        }

        private string GroupPath(string path)
        {
            bool asset = path.StartsWith(ProjectPrefix + "Assets/", StringComparison.Ordinal)
                || path.StartsWith(ProjectPrefix + "Packages/", StringComparison.Ordinal);
            return asset && path.EndsWith(".meta", StringComparison.Ordinal)
                ? path.Substring(0, path.Length - 5) : path;
        }
    }
}
