using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    public sealed class LocalChanges
    {
        private readonly string project;
        public LocalChanges(string project) => this.project = project;

        private string Git(string args, CancellationToken token, string input = null,
            Dictionary<string, string> env = null, string options = "") =>
            GitProcess.Run(project, args, token, input: input, environment: env, gitOptions: options, finishNaturally: env != null);

        private string IndexPath(CancellationToken token) =>
            Git("rev-parse --path-format=absolute --git-path index", token).TrimEnd('\r', '\n');

        internal SetupCheck CommitIdentity(CancellationToken token) => GitSetup.CommitIdentity(args => Git(args, token));

        private static void Stale() => throw new IOException("Repository or selection changed. A fresh review is required.");

        public LocalReview Review(LocalAction action, string[] selection, CancellationToken token) =>
            Review(action, selection, token, includePatch: true);

        internal LocalReview Review(LocalAction action, string[] selection, CancellationToken token, bool includePatch)
        {
            string index = IndexPath(token);
            string scratch = index + ".ugc-" + Guid.NewGuid().ToString("N");
            try { return Prepare(action, selection, index, scratch, token, includePatch); }
            finally { File.Delete(scratch); }
        }

        private LocalReview Prepare(LocalAction action, string[] selection, string index, string scratch, CancellationToken token, bool includePatch)
        {
            var state = new GitStatusReader(project).Read(token);
            if (state.Operation != null || state.Groups.SelectMany(g => g.Members).Any(p => p.Conflict))
                throw new IOException("Finish the current Git operation or resolve conflicts before using local changes.");
            if (state.Branch == "(detached)") throw new IOException("Switch to a local branch before making changes.");
            if (action == LocalAction.Delete) return UntrackedFiles.Review(state, selection, token);
            if (action == LocalAction.Commit)
            {
                var identity = CommitIdentity(token);
                if (identity.Status == SetupStatus.Blocked) throw new IOException(identity.Detail);
            }
            var keys = new HashSet<string>(selection, StringComparer.Ordinal);
            if ((action == LocalAction.CommitSelected || action == LocalAction.Unstage) &&
                state.FindSplitStagedMove(keys) is { } split)
                throw new IOException("Select both " + split.first.DisplayPath + " and " + split.second.DisplayPath +
                    " to keep the Unity asset and its .meta together. Clear filters if needed.");
            var groups = state.Groups.Where(g => keys.Contains(g.Path)).ToArray();
            bool revert = action == LocalAction.Revert;
            if (revert && (groups.Length == 0 || groups.Length != keys.Count || groups.Any(g => !g.CanRevert)))
                throw new IOException("Select tracked working files with edits or deletions. For a staged deletion, unstage the group first, then review Revert.");
            var selected = groups.SelectMany(g => g.Members).ToArray();
            if (File.Exists(index)) File.Copy(index, scratch);
            var env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = scratch };
            // Reserve a regular file so Git cannot run hooks for the scratch index and
            // LFS cannot install them in a new directory. Scratch writes finish before disposal.
            string hooksPath = scratch + ".no-hooks";
            using var noHooks = new FileStream(hooksPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.Read, 1, FileOptions.DeleteOnClose);
            string isolated = "-c " + GitProcess.Arg("core.hooksPath=" + hooksPath.Replace('\\', '/')) + " ";
            string before = Git("write-tree", token, env: env, options: isolated).Trim();
            string baseTree = before;
            var affected = new HashSet<string>(StringComparer.Ordinal);
            var workingHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var path in selected)
            {
                if (action == LocalAction.CommitSelected && !path.Staged) continue;
                if (revert)
                {
                    if (!path.CanRevert) continue;
                    affected.Add(path.Path);
                    workingHashes.Add(path.Path, RevertFiles.WorkingHash(state.Root, path.Path));
                    continue;
                }
                if (action == LocalAction.Stage && !path.Unstaged && !path.Untracked) continue;
                if (action == LocalAction.Unstage && !path.Staged) continue;
                // A staged gitlink is an immutable index entry. Committing it does not
                // enter or update the submodule's working tree.
                if (path.Path.EndsWith("/", StringComparison.Ordinal) ||
                    (action != LocalAction.CommitSelected && path.Submodule?.StartsWith("S", StringComparison.Ordinal) == true))
                    throw new IOException("Manage nested repositories and submodules separately.");
                affected.Add(path.Path);
                if (path.OriginalPath != null && (action == LocalAction.Stage ? path.XY[1] == 'R' : path.XY[0] == 'R'))
                    affected.Add(path.OriginalPath);
            }
            void UpdatePaths(string command) =>
                GitProcess.Run(state.Root, command + " --pathspec-from-file=- --pathspec-file-nul", token,
                    input: string.Join("\0", affected) + "\0", environment: env,
                    gitOptions: GitProcess.LiteralPathspecs + isolated, finishNaturally: true);

            string headTree = state.Head == "(initial)"
                ? GitProcess.Run(project, "hash-object -w -t tree --stdin", token, input: "", finishNaturally: true).Trim() : state.Head;
            if (action == LocalAction.CommitSelected)
            {
                if (affected.Count == 0) throw new IOException("Select a staged change to commit.");
                baseTree = headTree;
                Git("read-tree " + headTree, token, env: env, options: isolated);
                UpdatePaths("restore --staged --source=" + before);
            }
            else if (action == LocalAction.Commit)
                baseTree = headTree;
            else
            {
                if (affected.Count == 0) throw new IOException("Select changes that can be " + (action == LocalAction.Stage ? "staged." : "unstaged."));
                string command = revert ? "add -u" : action == LocalAction.Stage ? "add -A" : "restore --staged --source=" + headTree;
                UpdatePaths(command);
            }
            string after = Git("write-tree", token, env: env, options: isolated).Trim();
            // Revert compares the selected working copies to the versions in the real index.
            if (revert)
            {
                (before, after) = (after, before);
                baseTree = before;
            }
            string endpoints = baseTree + " " + after + " --";
            string diffArgs = "diff --no-color --no-ext-diff --no-textconv --no-renames --ignore-submodules=none ";
            string[] paths = GitProcess.Run(state.Root, diffArgs + "--name-only -z " + endpoints, token)
                .Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
            if (paths.Length == 0) throw new IOException("There are no changes to " + action.ToString().ToLowerInvariant() + ".");
            if (action != LocalAction.Commit && paths.Any(p => !affected.Contains(p)))
                throw new IOException("The selection expands to other paths. Refresh and select the individual files.");
            if (revert && paths.Length != affected.Count) Stale();
            string diff = includePatch ? GitProcess.Run(state.Root, diffArgs + "--patch --full-index " + endpoints, token, preview: true) : "";
            return new LocalReview(action, state, before, after, diff, selection, paths, affected,
                selected.Any(p => p.Staged && p.Unstaged), revert ? paths.Select(p => workingHashes[p]).ToArray() : null);
        }

        internal string Revert(LocalReview review, Action<IReadOnlyDictionary<string, string>> beforeWrite)
        {
            if (review.Action != LocalAction.Revert) throw new ArgumentException("Expected a Revert review.");
            string index = IndexPath(CancellationToken.None);
            using (new FileStream(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            try
            {
                if (!review.Matches(Review(LocalAction.Revert, review.Selection.ToArray(), CancellationToken.None, includePatch: false))) Stale();
                return RevertFiles.Restore(review, index, beforeWrite);
            }
            finally { File.Delete(index + ".lock"); }
        }

        internal string Delete(LocalReview review, Action beforeWrite)
        {
            if (review.Action != LocalAction.Delete) throw new ArgumentException("Expected a deletion review.");
            string index = IndexPath(CancellationToken.None);
            using (new FileStream(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            try
            {
                if (!review.Matches(Review(LocalAction.Delete, review.Selection.ToArray(), CancellationToken.None))) Stale();
                beforeWrite();
                return UntrackedFiles.Delete(review, index);
            }
            finally { File.Delete(index + ".lock"); }
        }

        internal static string FileDiff(LocalReview review, string path, CancellationToken token)
        {
            if (!review.Paths.Contains(path, StringComparer.Ordinal)) throw new IOException("Select a file in this review.");
            string from = review.IsCommit ? review.Head : review.Before;
            if (from == "(initial)") from = GitProcess.Run(review.Root, "hash-object -t tree --stdin", token, input: "").Trim();
            string endpoints = from + " " + review.After + " -- " + GitProcess.Arg(path);
            const string diff = "diff --no-color --no-ext-diff --no-textconv --no-renames --ignore-submodules=none ";
            if (GitProcess.Run(review.Root, diff + "--name-only -z " + endpoints, token, gitOptions: GitProcess.LiteralPathspecs) != path + "\0")
                throw new IOException("This path also matches a directory in the other revision. Choose an individual changed file.");
            return GitProcess.Run(review.Root, diff + endpoints, token, gitOptions: GitProcess.LiteralPathspecs, preview: true);
        }

        public string Apply(LocalReview review, string message, bool includeExtras, CancellationToken token)
        {
            if (review.Action == LocalAction.Revert || review.Action == LocalAction.Delete)
                throw new InvalidOperationException("Changing working files requires a Unity checkout safety check.");
            if (review.IsCommit)
            {
                if (string.IsNullOrWhiteSpace(message)) throw new IOException("Enter a commit message.");
                if (review.Action == LocalAction.CommitSelected)
                {
                    var identity = CommitIdentity(token);
                    if (identity.Status == SetupStatus.Blocked) throw new IOException(identity.Detail);
                }
                if (review.Extras.Count != 0 && !includeExtras) throw new IOException("Confirm the staged paths outside your selection.");
                if (!review.Matches(Review(review.Action, review.Selection.ToArray(), token, includePatch: false))) Stale();
                return GuardedCommit.Run(review, message, token);
            }

            string index = IndexPath(token);
            string guard = index + ".lock";
            // Participate in Git's index lock protocol. Publish only a freshly reproduced
            // candidate; keep untouched entries and flags from the current on-disk index.
            using (new FileStream(guard, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            string scratch = index + ".ugc-" + Guid.NewGuid().ToString("N");
            try
            {
                var current = Prepare(review.Action, review.Selection.ToArray(), index, scratch, token, includePatch: false);
                if (!review.Matches(current)) Stale();
                token.ThrowIfCancellationRequested();
                PublishIndex(scratch, index, token);
            }
            finally
            {
                try { File.Delete(scratch); }
                finally { File.Delete(guard); }
            }
            try
            {
                string hooks = Git("rev-parse --path-format=absolute --git-path hooks", CancellationToken.None).TrimEnd('\r', '\n');
                if (File.Exists(Path.Combine(hooks, "post-index-change")))
                    GitProcess.Run(review.Root, "hook run post-index-change -- 0 0", CancellationToken.None, finishNaturally: true);
                GitProcess.Run(review.Root, "diff --cached --quiet --no-ext-diff --ignore-submodules=none " + review.After + " --", CancellationToken.None);
            }
            catch (IOException ex)
            {
                throw new IOException("The index was updated. A hook or the follow-up check failed. Refresh and inspect the staged paths.", ex);
            }
            return review.Action == LocalAction.Stage ? "Staged reviewed paths." : "Unstaged reviewed paths.";
        }

        internal static void PublishIndex(string candidate, string index, CancellationToken token)
        {
            if (!File.Exists(index))
            {
                File.Move(candidate, index);
                return;
            }
            // A Windows reader can briefly deny delete sharing even with Git's writer lock held.
            // Retry only the atomic replacement while both original files still exist.
            for (int attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try { File.Replace(candidate, index, null); return; }
                catch (IOException) when (attempt < 5 && File.Exists(candidate) && File.Exists(index))
                {
                    Thread.Sleep(40 << attempt);
                }
            }
        }
    }
}
