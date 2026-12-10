using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityGitControl.Core
{
    public enum LocalAction { Stage, Unstage, Commit, Revert, CommitSelected, Delete }

    public sealed class LocalReview
    {
        public LocalAction Action { get; }
        public bool IsCommit => Action == LocalAction.Commit || Action == LocalAction.CommitSelected;
        public string Root { get; }
        public string ProjectPrefix { get; }
        public string Branch { get; }
        public string Head { get; }
        public string Before { get; }
        public string After { get; }
        public string Diff { get; }
        public IReadOnlyList<string> Selection { get; }
        public IReadOnlyList<string> Paths { get; }
        public IReadOnlyList<string> Extras { get; }
        public bool PartiallyStaged { get; }
        public IReadOnlyList<string> WorkingHashes { get; }
        private readonly string[] partiallyStagedPaths;

        public LocalReview(LocalAction action, RepositoryState state, string before, string after,
            string diff, string[] selection, string[] paths, IEnumerable<string> selectedPaths, bool partial, string[] workingHashes = null)
        {
            Action = action;
            Root = state.Root;
            ProjectPrefix = state.ProjectPrefix;
            Head = state.Head;
            Branch = state.Branch;
            Before = before;
            After = after;
            Diff = diff;
            Selection = Array.AsReadOnly((string[])selection.Clone());
            Paths = Array.AsReadOnly(paths);
            Extras = Array.AsReadOnly(paths.Except(selectedPaths, StringComparer.Ordinal).ToArray());
            PartiallyStaged = partial;
            partiallyStagedPaths = Array.Empty<string>();
            if (partial && (action == LocalAction.Stage || action == LocalAction.Unstage))
            {
                var included = new HashSet<string>(paths, StringComparer.Ordinal);
                partiallyStagedPaths = state.Groups.SelectMany(g => g.Members)
                    .Where(p => included.Contains(p.Path) && p.Staged && p.Unstaged).Select(p => p.Path).ToArray();
            }
            WorkingHashes = Array.AsReadOnly(workingHashes ?? Array.Empty<string>());
        }

        public bool Matches(LocalReview other) =>
            Action == other.Action && Root == other.Root && Branch == other.Branch && Head == other.Head
            && Before == other.Before && After == other.After && Paths.SequenceEqual(other.Paths)
            && Extras.SequenceEqual(other.Extras) && WorkingHashes.SequenceEqual(other.WorkingHashes)
            && partiallyStagedPaths.SequenceEqual(other.partiallyStagedPaths);
    }
}
