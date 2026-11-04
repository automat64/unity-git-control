using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UnityGitControl.Core;
using static UnityGitControl.GitCli.GitProcess;

namespace UnityGitControl.GitCli
{
    public sealed class BranchCheckout
    {
        private readonly GitHistory history;
        public BranchCheckout(string project) { history = new GitHistory(project); }
        private static string Git(string root, string args) => Run(root, args, CancellationToken.None).TrimEnd('\r', '\n');

        private void RequireCurrent(BranchSnapshot expected, BranchRef target)
        {
            var now = history.Branches();
            var s = now.Local;
            if (s.Root != expected.Local.Root || s.Head != expected.Local.Head || s.Branch != expected.Local.Branch)
                throw new IOException("HEAD changed. Refresh Branches and review the destination again.");
            if (s.Head == "(initial)") throw new IOException("Create the first commit before switching branches.");
            if (s.Operation != null) throw new IOException("Finish the ongoing Git operation before switching branches.");
            if (s.Groups.Count != 0) throw new IOException("Switch requires a clean index and working tree, including untracked files. Review Changes.");
            var entries = Git(s.Root, "ls-files -v -z").Split('\0');
            if (entries.Any(e => e.Length > 0 && (e[0] == 'S' || char.IsLower(e[0]))))
                throw new IOException("Git hides changes for skip-worktree or assume-unchanged entries. Review these entries with Git before switching.");
            var actual = now.Refs.SingleOrDefault(r => r.FullName == target.FullName);
            if (actual == null || actual.Tip != target.Tip) throw new IOException("The destination branch changed. Refresh Branches and select it again.");
            if (!actual.IsLocal || actual.SymbolicTarget.Length != 0 || actual.Name == s.Branch || actual.InWorktree ||
                actual.Name == "@" || actual.Name == "HEAD" || actual.Name.StartsWith("-", StringComparison.Ordinal))
                throw new IOException("Choose an existing local branch that is available in this worktree.");
            if (s.Branch == "(detached)" && Git(s.Root, "for-each-ref --count=1 --format=%(refname) --contains=" + s.Head + " refs/heads/").Length == 0)
                throw new IOException("Preserve this detached commit on a local branch with Git before switching.");
        }

        public (string[] paths, string[] lfsPaths) Prepare(BranchSnapshot snapshot, BranchRef target)
        {
            RequireCurrent(snapshot, target);
            var s = snapshot.Local;
            string version = s.ProjectPrefix + "ProjectSettings/ProjectVersion.txt";
            string manifest = s.ProjectPrefix + "Packages/manifest.json";
            string tracked = Git(s.Root, "ls-tree --name-only -z " + target.Tip + " -- " + Arg(version) + " " + Arg(manifest));
            string[] present = tracked.Split('\0');
            if (!present.Contains(version) || !present.Contains(manifest))
                throw new IOException("The destination does not contain this Unity project's version and package manifest.");
            var paths = GitCheckout.ChangedPaths(s.Root, s.Head, target.Tip);
            if (paths.Contains(version, StringComparer.OrdinalIgnoreCase))
                throw new IOException("The target changes the Unity project version. Close the Editor and switch with Git.");
            // Deletions still matter for scene safety, but need no destination LFS object.
            var written = Git(s.Root, "diff --name-only --diff-filter=d --no-renames -z " + s.Head + " " + target.Tip + " --")
                .Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
            var lfs = GitCheckout.LfsPaths(s.Root, target.Tip, written);
            if (lfs.Length > 0) RequireLocalLfs(s.Root, target.Tip, lfs);
            return (paths, lfs);
        }

        private static void RequireLocalLfs(string root, string tip, string[] paths)
        {
            GitCheckout.RequireLfsFilter(root);
            string media = Git(root, "lfs env").Split('\n').FirstOrDefault(s => s.StartsWith("LocalMediaDir=", StringComparison.Ordinal));
            if (media == null) throw new IOException("Git LFS could not locate its local object store.");
            string store = media.Substring("LocalMediaDir=".Length).TrimEnd('\r');
            foreach (string path in paths)
            {
                string blob = Arg(tip + ":" + path);
                if (long.Parse(Git(root, "cat-file -s " + blob)) > 1024) continue;
                string pointer = Git(root, "cat-file blob " + blob);
                if (!pointer.StartsWith("version https://git-lfs.github.com/spec/v1\n", StringComparison.Ordinal)) continue;
                string oid = pointer.Split('\n').FirstOrDefault(l => l.StartsWith("oid sha256:", StringComparison.Ordinal))?.Substring(11);
                string size = pointer.Split('\n').FirstOrDefault(l => l.StartsWith("size ", StringComparison.Ordinal))?.Substring(5);
                if (oid == null || oid.Length != 64 || !oid.All(Uri.IsHexDigit) || !long.TryParse(size, out long bytes))
                    throw new IOException("Invalid Git LFS pointer in the destination: " + path);
                var file = new FileInfo(Path.Combine(store, oid.Substring(0, 2), oid.Substring(2, 2), oid));
                if (!file.Exists || file.Length != bytes)
                    throw new IOException("Fetch the destination's Git LFS objects before switching. Missing object for " + path);
            }
        }

        public string Apply(BranchSnapshot snapshot, BranchRef target, string[] lfsPaths) =>
            Apply(snapshot, target, lfsPaths, () => { });

        internal string Apply(BranchSnapshot snapshot, BranchRef target, string[] lfsPaths, Action beforeWrite)
        {
            string root = snapshot.Local.Root;
            RequireCurrent(snapshot, target);
            // Native Git holds the destination ref at the inspected OID until checkout completes.
            // Closing stdin aborts the verify-only transaction, including on a failed switch.
            using var guard = new Process { StartInfo = StartInfo(root, "git", "update-ref --stdin") };
            guard.Start();
            try
            {
                _ = guard.StandardError.ReadToEndAsync();
                byte[] transaction = Encoding.UTF8.GetBytes("start\noption no-deref\nverify " + target.FullName + " " + target.Tip + "\nprepare\n");
                var input = guard.StandardInput.BaseStream;
                input.Write(transaction, 0, transaction.Length);
                input.Flush();
                Expect(guard, "start: ok");
                Expect(guard, "prepare: ok");
                beforeWrite();
                RequireCurrent(snapshot, target);
                try
                {
                    Run(root, "-c filter.lfs.required=true switch --no-guess --no-recurse-submodules --no-overwrite-ignore -- " + Arg(target.Name), CancellationToken.None, finishNaturally: true);
                }
                catch (IOException ex)
                {
                    throw new IOException("Git could not finish the switch. Inspect the current branch and Changes before retrying. " + ex.Message, ex);
                }
            }
            finally
            {
                guard.StandardInput.Close();
                guard.WaitForExit();
            }
            var actual = history.Branches().Local;
            if (actual.Branch != target.Name || actual.Head != target.Tip)
                throw new IOException("The checkout result changed. Inspect the current branch and Changes before retrying.");
            GitCheckout.VerifyHydrated(root, lfsPaths);
            if (actual.Groups.Count != 0)
                throw new IOException("Switched to " + target.Name + ", but the worktree has changes after checkout. Review Changes.");
            return "Switched to " + target.Name + " at " + target.Tip.Substring(0, 8) + ".";
        }

        private static void Expect(Process guard, string expected)
        {
            var line = guard.StandardOutput.ReadLineAsync();
            if (!line.Wait(5000) || line.Result != expected)
                throw new IOException("Git could not lock the reviewed destination. Refresh Branches before switching.");
        }
    }
}
