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
            Dictionary<string, string> env = null) =>
            GitProcess.Run(project, args, token, input: input, environment: env, finishNaturally: env != null);

        private string IndexPath(CancellationToken token) =>
            Git("rev-parse --path-format=absolute --git-path index", token).TrimEnd('\r', '\n');

        private static void Stale() => throw new IOException("Repository or selection changed. A fresh review is required.");

        public LocalReview Review(LocalAction action, string[] selection, CancellationToken token)
        {
            string index = IndexPath(token);
            string scratch = index + ".ugc-" + Guid.NewGuid().ToString("N");
            try { return Prepare(action, selection, index, scratch, token); }
            finally { File.Delete(scratch); }
        }

        private LocalReview Prepare(LocalAction action, string[] selection, string index, string scratch, CancellationToken token)
        {
            var state = new GitStatusReader(project).Read(token);
            if (state.Operation != null || state.Groups.SelectMany(g => g.Members).Any(p => p.Conflict))
                throw new IOException("Finish the current Git operation or resolve conflicts before using local changes.");
            if (state.Branch == "(detached)") throw new IOException("Switch to a local branch before making changes.");
            var keys = new HashSet<string>(selection, StringComparer.Ordinal);
            var selected = state.Groups.Where(g => keys.Contains(g.Path)).SelectMany(g => g.Members).ToArray();
            if (File.Exists(index)) File.Copy(index, scratch);
            var env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = scratch };
            // Proposing an index edit must not invoke the repository's post-index-change
            // hook on a throwaway index. Notify it once after actual publication.
            string isolated = "-c \"core.hooksPath=" + scratch.Replace('\\', '/') + ".no-hooks\" ";
            string before = Git(isolated + "write-tree", token, env: env).Trim();
            string baseTree = before;
            var affected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in selected)
            {
                if (action == LocalAction.Stage && !path.Unstaged && !path.Untracked) continue;
                if (action == LocalAction.Unstage && !path.Staged) continue;
                if (path.Path.EndsWith("/", StringComparison.Ordinal) || path.Submodule?.StartsWith("S", StringComparison.Ordinal) == true)
                    throw new IOException("Manage nested repositories and submodules separately.");
                affected.Add(path.Path);
                if (path.OriginalPath != null && (action == LocalAction.Stage ? path.XY[1] == 'R' : path.XY[0] == 'R'))
                    affected.Add(path.OriginalPath);
            }
            string headTree = state.Head == "(initial)"
                ? GitProcess.Run(project, "hash-object -w -t tree --stdin", token, input: "", finishNaturally: true).Trim() : state.Head;
            if (action == LocalAction.Commit)
                baseTree = headTree;
            else
            {
                if (affected.Count == 0) throw new IOException("Select changes that can be " + (action == LocalAction.Stage ? "staged." : "unstaged."));
                string command = action == LocalAction.Stage ? "add -A" : "restore --staged --source=" + headTree;
                GitProcess.Run(state.Root, isolated + command + " --pathspec-from-file=- --pathspec-file-nul", token,
                    input: string.Join("\0", affected) + "\0", environment: env, finishNaturally: true);
            }
            string after = Git(isolated + "write-tree", token, env: env).Trim();
            string endpoints = baseTree + " " + after + " --";
            string diffArgs = "diff --no-color --no-ext-diff --no-textconv --no-renames --ignore-submodules=none ";
            string[] paths = GitProcess.Run(state.Root, diffArgs + "--name-only -z " + endpoints, token)
                .Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
            if (paths.Length == 0) throw new IOException("There are no changes to " + action.ToString().ToLowerInvariant() + ".");
            if (action != LocalAction.Commit && paths.Any(p => !affected.Contains(p)))
                throw new IOException("The selection expands to other paths. Refresh and select the individual files.");
            string diff = GitProcess.Run(state.Root, diffArgs + "--patch --full-index " + endpoints, token);
            return new LocalReview(action, state, before, after, diff, selection, paths, affected,
                selected.Any(p => p.Staged && p.Unstaged));
        }

        public string Apply(LocalReview review, string message, bool includeExtras, CancellationToken token)
        {
            if (review.Action == LocalAction.Commit)
            {
                if (string.IsNullOrWhiteSpace(message)) throw new IOException("Enter a commit message.");
                if (review.Extras.Count != 0 && !includeExtras) throw new IOException("Confirm the staged paths outside your selection.");
                if (!review.Matches(Review(review.Action, review.Selection.ToArray(), token))) Stale();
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
                var current = Prepare(review.Action, review.Selection.ToArray(), index, scratch, token);
                if (!review.Matches(current)) Stale();
                token.ThrowIfCancellationRequested();
                if (File.Exists(index)) File.Replace(scratch, index, null);
                else File.Move(scratch, index);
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
    }
}
