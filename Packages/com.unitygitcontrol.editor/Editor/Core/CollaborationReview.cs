using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityGitControl.Core
{
    public sealed class FileLock
    {
        public readonly string Id, Path, Owner;
        public readonly bool Mine;
        public FileLock(string id, string path, string owner, bool mine)
        {
            Id = id; Path = path; Owner = owner; Mine = mine;
        }
    }

    public sealed class LockSnapshot
    {
        public readonly string Root, Branch, Remote, Context;
        public readonly DateTime CheckedUtc;
        public readonly IReadOnlyList<FileLock> Locks;
        public LockSnapshot(string root, string branch, string remote, string context, IEnumerable<FileLock> locks)
        {
            Root = root; Branch = branch; Remote = remote; Context = context;
            CheckedUtc = DateTime.UtcNow;
            Locks = Array.AsReadOnly(locks.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray());
        }

        public FileLock Find(string path) => Locks.FirstOrDefault(entry => entry.Path == path);
    }

    public sealed class LockRuleReview
    {
        public readonly string Root, Head, Branch, Path, Rule, AttributesHash;
        public readonly bool ByExtension, NeedsChange, UsesLfs;

        public LockRuleReview(RepositoryState state, string path, bool byExtension, string rule, string attributesHash,
            bool needsChange, bool usesLfs)
        {
            Root = state.Root; Head = state.Head; Branch = state.Branch; Path = path; Rule = rule;
            ByExtension = byExtension; AttributesHash = attributesHash; NeedsChange = needsChange; UsesLfs = usesLfs;
        }
    }

    public sealed class ConflictReview
    {
        public readonly string Root, Prefix, Path, Branch, Head, Operation, Stages, WorkingHash, Details, Output;
        public ConflictReview(RepositoryState state, string path, string stages, string workingHash, string details, string output)
        {
            Root = state.Root; Prefix = state.ProjectPrefix; Branch = state.Branch; Head = state.Head; Operation = state.Operation;
            Path = path; Stages = stages; WorkingHash = workingHash; Details = details; Output = output;
        }
    }
}
