using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityGitControl.Core
{
    public enum LocalAction { Stage, Unstage, Commit }

    public sealed class LocalReview
    {
        public LocalAction Action { get; }
        public string Root { get; }
        public string Branch { get; }
        public string Head { get; }
        public string Before { get; }
        public string After { get; }
        public string Diff { get; }
        public IReadOnlyList<string> Selection { get; }
        public IReadOnlyList<string> Paths { get; }
        public IReadOnlyList<string> Extras { get; }
        public bool PartiallyStaged { get; }

        public LocalReview(LocalAction action, RepositoryState state, string before, string after,
            string diff, string[] selection, string[] paths, IEnumerable<string> selectedPaths, bool partial)
        {
            Action = action;
            Root = state.Root;
            Head = state.Head;
            Branch = state.Branch;
            Before = before;
            After = after;
            Diff = diff;
            Selection = Array.AsReadOnly((string[])selection.Clone());
            Paths = Array.AsReadOnly(paths);
            Extras = Array.AsReadOnly(paths.Except(selectedPaths, StringComparer.Ordinal).ToArray());
            PartiallyStaged = partial;
        }

        public bool Matches(LocalReview other) =>
            Action == other.Action && Root == other.Root && Branch == other.Branch && Head == other.Head
            && Before == other.Before && After == other.After && Paths.SequenceEqual(other.Paths)
            && Extras.SequenceEqual(other.Extras);
    }
}
