using System;
using System.Collections.Generic;

namespace UnityGitControl.Core
{
    public sealed class BranchRef
    {
        public readonly string FullName, Tip, SymbolicTarget;
        public readonly bool InWorktree;
        public bool IsLocal => FullName.StartsWith("refs/heads/", StringComparison.Ordinal);
        public string Name => FullName.Substring(IsLocal ? 11 : 13);

        public BranchRef(string fullName, string tip, string symbolicTarget, bool inWorktree)
        {
            FullName = fullName;
            Tip = tip;
            SymbolicTarget = symbolicTarget;
            InWorktree = inWorktree;
        }

        public override string ToString() => (IsLocal ? "Local   " : "Remote   ") + Name +
            (SymbolicTarget.Length == 0 ? "" : " → " + SymbolicTarget.Substring("refs/".Length)) +
            "   " + Tip.Substring(0, 8);
    }

    public sealed class BranchSnapshot
    {
        public readonly RepositoryState Local;
        public readonly IReadOnlyList<BranchRef> Refs;
        public BranchSnapshot(RepositoryState local, List<BranchRef> refs) { Local = local; Refs = refs.AsReadOnly(); }
    }

    public sealed class HistoryCommit
    {
        public readonly string Id, Date, Author, Subject;
        public HistoryCommit(string id, string date, string author, string subject)
        { Id = id; Date = date; Author = author; Subject = subject; }
        public override string ToString() => Id.Substring(0, 8) + "   " + Date + "   " + Author + "   " + Subject;
    }

    public sealed class HistoryPath
    {
        public readonly string Status, Path, Previous;
        public HistoryPath(string status, string path, string previous) { Status = status; Path = path; Previous = previous; }
        public override string ToString() => Status + "   " + (Previous == null ? Path : Previous + " → " + Path);
    }
}
