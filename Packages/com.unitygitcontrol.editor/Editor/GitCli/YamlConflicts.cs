using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    public sealed class YamlConflicts
    {
        private const int SizeLimit = 8 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string project, tool;
        public YamlConflicts(string project, string tool) { this.project = project; this.tool = tool; }

        private static string Git(string root, string args) => GitProcess.Run(root, args, CancellationToken.None);
        private static string Stages(string root, string path) => Git(root, "ls-files --unmerged -z -- " + GitProcess.Arg(path));
        private RepositoryState State() => new GitStatusReader(project).Read(CancellationToken.None);

        private static string Hash(string file)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(file);
            return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        private static bool IsYaml(string text)
        {
            string start = text.TrimStart('\uFEFF');
            return start.StartsWith("%YAML 1.1", StringComparison.Ordinal) && start.IndexOf("\n%TAG !u! tag:unity3d.com,2011:", StringComparison.Ordinal) >= 0
                && start.IndexOf("\n--- !u!", StringComparison.Ordinal) >= 0 && !text.Contains("\0")
                && !Regex.IsMatch(text, @"^(<<<<<<<|=======|>>>>>>>)", RegexOptions.Multiline);
        }

        private static string ReadYaml(string path)
        {
            if (new FileInfo(path).Length > SizeLimit) throw new IOException("This file exceeds the 8 MiB merge review limit.");
            string text = Utf8.GetString(File.ReadAllBytes(path));
            if (!IsYaml(text)) throw new IOException("The file is not a supported text-serialized Unity YAML document.");
            return text;
        }

        public ConflictReview Review(string path)
        {
            var state = State();
            if (!state.Groups.SelectMany(g => g.Members).Any(m => m.Path == path && m.Conflict))
                throw new IOException("This path is no longer conflicted. Refresh Pending Changes.");
            string stages = Stages(state.Root, path);
            var ids = new string[4];
            var modes = new string[4];
            foreach (string record in stages.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int tab = record.IndexOf('\t');
                var fields = record.Substring(0, tab).Split(' ');
                if (fields.Length != 3 || record.Substring(tab + 1) != path || !int.TryParse(fields[2], out int stage)
                    || stage < 1 || stage > 3 || ids[stage] != null || !Regex.IsMatch(fields[1], @"\A([a-f0-9]{40}|[a-f0-9]{64})\z"))
                    throw new IOException("Unexpected Git conflict stages. Inspect the index externally.");
                ids[stage] = fields[1]; modes[stage] = fields[0];
            }
            string details = "Base (1)   " + (ids[1] ?? "absent") + "\nOurs (2)   " + (ids[2] ?? "absent")
                + "\nTheirs (3)   " + (ids[3] ?? "absent");
            ConflictReview Manual(string why) => new ConflictReview(state, path, stages, null, details + "\n" + why, null);
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if ((ext != ".unity" && ext != ".prefab") || !path.StartsWith(state.ProjectPrefix + "Assets/", StringComparison.Ordinal)
                || ids.Skip(1).Any(id => id == null) || modes.Skip(1).Any(mode => mode != modes[1]) || (modes[1] != "100644" && modes[1] != "100755"))
                return Manual("Resolve this conflict manually. Smart Merge requires a scene or prefab in Assets with three regular-file revisions of the same mode.");
            if (!File.Exists(tool)) return Manual("UnityYAMLMerge was not found in the active Editor installation.");
            string temp = Path.Combine(Path.GetTempPath(), "ugc-merge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string file = WorktreeFile.Resolve(state.Root, path);
                string working = Hash(file);
                for (int stage = 1; stage <= 3; stage++)
                {
                    if (!long.TryParse(Git(state.Root, "cat-file -s " + ids[stage]).Trim(), out long size) || size > SizeLimit)
                        return Manual("A merge input exceeds the 8 MiB review limit.");
                    string input = Path.Combine(temp, stage + ext);
                    GitProcess.Run(state.Root, "cat-file blob " + ids[stage], CancellationToken.None, outputFile: input);
                    ReadYaml(input);
                }
                GitProcess.Run(temp, "merge -h --fallback none -o conflicts.txt 1" + ext + " 3" + ext + " 2" + ext + " merged" + ext,
                    CancellationToken.None, tool, mergeTool: true, finishNaturally: true);
                string output = ReadYaml(Path.Combine(temp, "merged" + ext));
                return new ConflictReview(state, path, stages, working, details, output);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is DecoderFallbackException)
            {
                string report = Path.Combine(temp, "conflicts.txt");
                string detail = ex.Message;
                if (File.Exists(report))
                {
                    using var reader = File.OpenText(report);
                    var excerpt = new char[2000];
                    int count = reader.ReadBlock(excerpt, 0, excerpt.Length);
                    detail += "\n" + new string(excerpt, 0, count) + (reader.Peek() >= 0 ? "\n…" : "");
                }
                return Manual(detail);
            }
            finally { Directory.Delete(temp, true); }
        }

        public string Apply(ConflictReview review) => Apply(review, () => { });

        internal string Apply(ConflictReview review, Action beforeWrite)
        {
            if (review?.Output == null || !IsYaml(review.Output)) throw new IOException("A clean merge preview is required.");
            var state = State();
            if (state.Root != review.Root || state.ProjectPrefix != review.Prefix || state.Branch != review.Branch ||
                state.Head != review.Head || state.Operation != review.Operation) throw Stale();
            string root = state.Root, arg = GitProcess.Arg(review.Path);
            string index = Git(root, "rev-parse --path-format=absolute --git-path index").TrimEnd('\r', '\n');
            string scratch = index + ".ugc-" + Guid.NewGuid().ToString("N");
            string candidate = scratch + ".yaml", backup = scratch + ".original";
            string file = WorktreeFile.Resolve(root, review.Path);
            string expectedEntry, candidateHash;
            string mode = review.Stages.Split(' ')[0];
            var env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = scratch };
            using (new FileStream(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            bool replaced = false, staged = false;
            try
            {
                if (Stages(root, review.Path) != review.Stages || Hash(file) != review.WorkingHash) throw Stale();
                File.WriteAllText(candidate, review.Output, Utf8);
                string oid = GitProcess.Run(root, "hash-object -w " + GitProcess.Arg("--path=" + review.Path) + " -- " + GitProcess.Arg(candidate), CancellationToken.None, finishNaturally: true).Trim();
                File.Copy(index, scratch);
                string options = "-c " + GitProcess.Arg("core.hooksPath=" + scratch + ".no-hooks") + " ";
                GitProcess.Run(root, "update-index --add --cacheinfo " + GitProcess.Arg(mode + "," + oid + "," + review.Path),
                    CancellationToken.None, environment: env, gitOptions: options, finishNaturally: true);
                string stagedEntry = GitProcess.Run(root, "ls-files --stage -z -- " + arg, CancellationToken.None, environment: env);
                expectedEntry = mode + " " + oid + " 0\t" + review.Path + "\0";
                if (stagedEntry != expectedEntry) throw Stale();
                candidateHash = Hash(candidate);
                beforeWrite();
                var last = State();
                if (last.Branch != review.Branch || last.Head != review.Head || last.Operation != review.Operation ||
                    Hash(WorktreeFile.Resolve(root, review.Path)) != review.WorkingHash) throw Stale();
                File.Replace(candidate, file, backup);
                replaced = true;
                if (Hash(backup) != review.WorkingHash || Hash(file) != candidateHash) throw Stale();
                File.Replace(scratch, index, null);
                staged = true;
            }
            catch (Exception ex) when (replaced && !staged)
            {
                throw new IOException("Working file was replaced, but the conflict was not staged. Inspect the file and its original backup at " + backup, ex);
            }
            finally
            {
                try { File.Delete(candidate); File.Delete(scratch); }
                finally { File.Delete(index + ".lock"); }
            }
            try
            {
                string hooks = Git(root, "rev-parse --path-format=absolute --git-path hooks").TrimEnd('\r', '\n');
                if (File.Exists(Path.Combine(hooks, "post-index-change"))) GitProcess.Run(root, "hook run post-index-change -- 0 0", CancellationToken.None, finishNaturally: true);
                if (Git(root, "ls-files --stage -z -- " + arg) != expectedEntry || Hash(file) != candidateHash)
                    throw Stale();
            }
            catch (IOException ex)
            {
                throw new IOException("Merge was applied. The index hook or final verification failed. Inspect the file and its original backup at " + backup, ex);
            }
            return "Merged and staged " + review.Path + ". Original working file saved at " + backup;
        }

        private static IOException Stale() => new IOException("The conflict or working file changed. Start a fresh review.");
    }
}
