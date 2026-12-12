using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    internal static class RevertFiles
    {
        internal static string WorkingHash(string root, string path)
        {
            string file = WorktreeFile.Resolve(root, path, allowMissing: true);
            try { return WorktreeFile.Hash(file); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        internal static string Restore(LocalReview review, string index, Action<IReadOnlyDictionary<string, string>> beforeWrite)
        {
            string temp = index + ".ugc-revert-" + Guid.NewGuid().ToString("N");
            string files = Path.Combine(temp, "files");
            Directory.CreateDirectory(files);
            var applied = new List<int>();
            var replacements = new string[review.Paths.Count];
            bool keepBackups = false;
            string Backup(int i) => Path.Combine(temp, "original", review.Paths[i]);
            try
            {
                var env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = Path.Combine(temp, "index") };
                File.Copy(index, env["GIT_INDEX_FILE"]);
                var paths = review.Paths.ToArray();
                var lfs = GitCheckout.LfsPaths(review.Root, review.After, paths);
                var expected = lfs.Length == 0 ? null : BranchCheckout.RequireLocalLfs(review.Root, review.After, lfs);
                // Run checkout filters and materialize the whole group before touching any user file.
                GitProcess.Run(review.Root, "checkout-index -z --stdin " + GitProcess.Arg("--prefix=" + files.Replace('\\', '/') + "/"),
                    CancellationToken.None, input: string.Join("\0", paths) + "\0", environment: env,
                    gitOptions: "-c filter.lfs.required=true ", finishNaturally: true);
                GitCheckout.VerifyHydrated(files, lfs);
                for (int i = 0; i < paths.Length; i++)
                {
                    replacements[i] = WorktreeFile.Hash(WorktreeFile.Resolve(files, paths[i]));
                    if (expected != null && expected.TryGetValue(paths[i], out string oid))
                    {
                        // Compare the rollback digest with the staged pointer before replacing any file.
                        string actual = BitConverter.ToString(Convert.FromBase64String(replacements[i])).Replace("-", "");
                        if (!string.Equals(actual, oid, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("Revert stopped. The restored data does not match the Git LFS SHA-256 for " +
                                paths[i] + ". Check the local LFS object and fetch it again.");
                    }
                    if (review.WorkingHashes[i] != null) Directory.CreateDirectory(Path.GetDirectoryName(Backup(i)));
                }
                beforeWrite(RestoredGuids(review, files));
                RequireCurrent(review);

                for (int i = 0; i < paths.Length; i++)
                {
                    string file = WorktreeFile.Resolve(review.Root, paths[i], allowMissing: true);
                    string candidate = Path.Combine(files, paths[i]);
                    if (review.WorkingHashes[i] == null) File.Move(candidate, file); // Refuses a recreated destination.
                    else File.Replace(candidate, file, Backup(i));
                    applied.Add(i);
                    // File.Replace captures the actual displaced bytes, even if an external editor raced the check.
                    if (review.WorkingHashes[i] != null && WorktreeFile.Hash(Backup(i)) != review.WorkingHashes[i]) throw Stale();
                }
                return "Reverted " + paths.Length + (paths.Length == 1 ? " working file" : " working files") + " to the reviewed index.";
            }
            catch (Exception failure) when (applied.Count > 0)
            {
                try
                {
                    for (int n = applied.Count - 1; n >= 0; n--)
                    {
                        int i = applied[n];
                        string path = review.Paths[i];
                        if (WorkingHash(review.Root, path) != replacements[i]) throw Stale();
                        string file = WorktreeFile.Resolve(review.Root, path);
                        if (review.WorkingHashes[i] == null) File.Delete(file);
                        else File.Replace(Backup(i), file, null);
                    }
                }
                catch (Exception rollback)
                {
                    keepBackups = true;
                    throw new IOException("Revert stopped after changing files. Inspect Pending Changes. Recovery files are in " + temp +
                        ". " + rollback.Message, failure);
                }
                throw;
            }
            finally
            {
                if (!keepBackups)
                {
                    foreach (string file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
                        if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, FileAttributes.Normal);
                    Directory.Delete(temp, true);
                }
            }
        }

        private static Dictionary<string, string> RestoredGuids(LocalReview review, string files)
        {
            var guids = new Dictionary<string, string>(StringComparer.Ordinal);
            var targets = new HashSet<string>(review.Paths, StringComparer.Ordinal);
            foreach (string path in review.Paths)
            {
                if (!path.EndsWith(".meta", StringComparison.Ordinal) ||
                    !(path.StartsWith(review.ProjectPrefix + "Assets/", StringComparison.Ordinal) ||
                      path.StartsWith(review.ProjectPrefix + "Packages/", StringComparison.Ordinal))) continue;
                string asset = path.Substring(0, path.Length - 5);
                string owner = Path.Combine(review.Root, asset);
                if (!File.Exists(owner) && !Directory.Exists(owner) && !targets.Contains(asset))
                    throw new IOException("Restore the missing asset or folder together with " + path + ".");
                using var reader = File.OpenText(Path.Combine(files, path));
                var header = new char[1024];
                int count = reader.ReadBlock(header, 0, header.Length);
                string line = new string(header, 0, count).Split('\n')
                    .FirstOrDefault(s => s.StartsWith("guid: ", StringComparison.Ordinal));
                if (line != null && Guid.TryParseExact(line.Substring(6).Trim(), "N", out var guid))
                    guids.Add(asset.Substring(review.ProjectPrefix.Length), guid.ToString("N"));
            }
            return guids;
        }

        private static void RequireCurrent(LocalReview review)
        {
            var state = new GitStatusReader(Path.Combine(review.Root, review.ProjectPrefix)).Read(CancellationToken.None);
            if (state.Branch != review.Branch || state.Head != review.Head || state.Operation != null ||
                state.Groups.Any(g => g.Members.Any(p => p.Conflict))) throw Stale();
            var selection = new HashSet<string>(review.Selection, StringComparer.Ordinal);
            var groups = state.Groups.Where(g => selection.Contains(g.Path)).ToArray();
            var currentPaths = groups.SelectMany(g => g.Members).Where(p => p.CanRevert).Select(p => p.Path);
            if (groups.Length != selection.Count || groups.Any(g => !g.CanRevert) ||
                !new HashSet<string>(review.Paths, StringComparer.Ordinal).SetEquals(currentPaths)) throw Stale();
            for (int i = 0; i < review.Paths.Count; i++)
            {
                string path = review.Paths[i];
                string file = WorktreeFile.Resolve(review.Root, path, allowMissing: true);
                if (!Directory.Exists(Path.GetDirectoryName(file)))
                    throw new IOException("Restore the deleted parent folder and its metadata together in Git before reverting " + path + ".");
                if (WorkingHash(review.Root, path) != review.WorkingHashes[i]) throw Stale();
            }
        }

        private static IOException Stale() => new IOException("Repository or working files changed. Start a fresh Revert review.");
    }
}
