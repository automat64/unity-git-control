using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
            string tracked = Run(s.Root, "ls-tree --name-only -z " + target.Tip + " -- " + Arg(version) + " " + Arg(manifest),
                CancellationToken.None, gitOptions: LiteralPathspecs);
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

        internal static IReadOnlyDictionary<string, string> RequireLocalLfs(string root, string tip, string[] paths)
        {
            GitCheckout.RequireLfsFilter(root);
            string media = Git(root, "lfs env").Split('\n').FirstOrDefault(s => s.StartsWith("LocalMediaDir=", StringComparison.Ordinal));
            if (media == null) throw new IOException("Git LFS could not locate its local object store.");
            string store = media.Substring("LocalMediaDir=".Length).TrimEnd('\r');
            // Ask for sizes first. A filter=lfs path can still point at an ordinary, very large blob.
            string requests = string.Join("\0", paths.Select(path => tip + ":" + path)) + "\0";
            string[] records = Run(root, "cat-file --batch-check --buffer -Z", CancellationToken.None, input: requests).Split('\0');
            if (records.Length != paths.Length + 1 || records[paths.Length].Length != 0) throw InvalidBatch();
            var expected = new Dictionary<string, string>(StringComparer.Ordinal);
            var small = new List<(string oid, int size, string path)>();
            for (int i = 0; i < paths.Length; i++)
            {
                string[] fields = records[i].Split(' ');
                if (fields.Length != 3 || fields[1] != "blob" ||
                    !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out long size)) throw InvalidBatch();
                string oid = GitHistory.ObjectId(fields[0]);
                if (size <= 1024) small.Add((oid, (int)size, paths[i]));
            }
            if (small.Count == 0) return expected;
            // Read each distinct pointer once, but keep the expected object ID for every destination.
            var candidates = small.GroupBy(c => c.oid, StringComparer.Ordinal).ToArray();
            string output = Path.Combine(Path.GetTempPath(), "ugc-lfs-pointers-" + Guid.NewGuid().ToString("N"));
            try
            {
                Run(root, "cat-file --batch --buffer -Z", CancellationToken.None,
                    input: string.Join("\0", candidates.Select(c => c.Key)) + "\0", outputFile: output);
                using var reader = new BinaryReader(File.OpenRead(output));
                foreach (var group in candidates)
                {
                    var candidate = group.First();
                    // Frame by byte count. A small ordinary blob may contain NULs or invalid UTF-8.
                    byte[] header = Encoding.ASCII.GetBytes(candidate.oid + " blob " + candidate.size.ToString(CultureInfo.InvariantCulture) + "\0");
                    if (!reader.ReadBytes(header.Length).SequenceEqual(header)) throw InvalidBatch();
                    byte[] content = reader.ReadBytes(candidate.size);
                    if (content.Length != candidate.size || reader.BaseStream.ReadByte() != 0) throw InvalidBatch();
                    string oid = RequirePointerObject(store, candidate.path, Encoding.UTF8.GetString(content));
                    if (oid != null)
                        foreach (var entry in group) expected[entry.path] = oid;
                }
                if (reader.BaseStream.ReadByte() != -1) throw InvalidBatch();
                return expected;
            }
            finally { File.Delete(output); }
        }

        private static IOException InvalidBatch() => new IOException("Git could not read the reviewed destination blobs. Refresh Branches and try again.");

        private static string RequirePointerObject(string store, string path, string pointer)
        {
            if (!pointer.StartsWith("version https://git-lfs.github.com/spec/v1\n", StringComparison.Ordinal)) return null;
            string oid = pointer.Split('\n').FirstOrDefault(l => l.StartsWith("oid sha256:", StringComparison.Ordinal))?.Substring(11);
            string size = pointer.Split('\n').FirstOrDefault(l => l.StartsWith("size ", StringComparison.Ordinal))?.Substring(5);
            if (oid == null || oid.Length != 64 || !oid.All(Uri.IsHexDigit) ||
                !long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes))
                throw new IOException("Invalid Git LFS pointer in the destination: " + path);
            var file = new FileInfo(Path.Combine(store, oid.Substring(0, 2), oid.Substring(2, 2), oid));
            if (!file.Exists || file.Length != bytes)
                throw new IOException("Fetch the destination's Git LFS objects before checkout. Missing object for " + path);
            return oid;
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
                    Run(root, "switch --no-guess --no-recurse-submodules --no-overwrite-ignore -- " + Arg(target.Name), CancellationToken.None, gitOptions: "-c filter.lfs.required=true ", finishNaturally: true);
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
