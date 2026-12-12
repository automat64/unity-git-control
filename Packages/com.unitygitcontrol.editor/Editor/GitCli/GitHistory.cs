using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityGitControl.Core;
using static UnityGitControl.GitCli.GitProcess;

namespace UnityGitControl.GitCli
{
    public sealed class GitHistory
    {
        public const int PageSize = 25;
        private readonly string project;

        public GitHistory(string project) { this.project = project; }
        private static string Git(string root, string args) => Run(root, args, CancellationToken.None);

        public BranchSnapshot Branches()
        {
            var state = new GitStatusReader(project).Read(CancellationToken.None);
            var refs = new List<BranchRef>();
            string records = Git(state.Root, "for-each-ref --sort=refname --format=%(refname)%00%(objectname)%00%(symref)%00%(worktreepath) refs/heads/ refs/remotes/");
            foreach (string line in records.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.TrimEnd('\r').Split('\0');
                if (parts.Length != 4) throw new IOException("Cannot read the local branch list.");
                refs.Add(new BranchRef(parts[0], ObjectId(parts[1]), parts[2], parts[3].Length != 0));
            }
            return new BranchSnapshot(state, refs);
        }

        internal static string ObjectId(string value)
        {
            if (value == null || (value.Length != 40 && value.Length != 64) || !value.All(Uri.IsHexDigit))
                throw new IOException("Select a valid Git object from this repository.");
            return value;
        }

        // Read one extra commit to detect another page. Every page uses the same tip.
        public List<HistoryCommit> Page(string root, string tip, string path, int offset, string message = null, DateTimeOffset? since = null)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            string filters = string.IsNullOrEmpty(message) ? "" : " --fixed-strings --regexp-ignore-case " + Arg("--grep=" + message);
            if (since.HasValue) filters += " --since-as-filter=" + since.Value.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            string args = "log" + filters + " --no-show-signature --no-notes --date-order -z --format=%H%x00%aI%x00%an%x00%s --max-count=" +
                (PageSize + 1) + " --skip=" + offset + (path == null ? " " : " --follow ") + ObjectId(tip) + " --";
            string output = path == null ? Git(root, args)
                : Run(root, args + " " + Arg(path), CancellationToken.None, gitOptions: LiteralPathspecs);
            var fields = output.Split('\0');
            var rows = new List<HistoryCommit>();
            for (int i = 0; i + 3 < fields.Length; i += 4)
                rows.Add(new HistoryCommit(ObjectId(fields[i]), fields[i + 1], fields[i + 2], fields[i + 3]));
            return rows;
        }

        // Diff a merge against its first parent and a true root against the empty tree.
        public (string parent, List<HistoryPath> paths) Changes(string root, string commit)
        {
            string[] parents = Git(root, "rev-list --parents -n 1 " + ObjectId(commit) + " --").TrimEnd().Split(' ');
            string parent = parents.Length > 1 ? ObjectId(parents[1]) : null;
            if (parent == null && Git(root, "cat-file -p " + commit).Split(new[] { "\n\n" }, 2, StringSplitOptions.None)[0]
                .Split('\n').Any(line => line.StartsWith("parent ", StringComparison.Ordinal)))
                throw new IOException("The parent is outside this shallow history. Deepen the clone to inspect its diff.");
            return (parent, ParseChanges(Git(root, DiffTree(parent, commit) + " --name-status -z --")));
        }

        internal static List<HistoryPath> ParseChanges(string records)
        {
            var fields = records.Split('\0');
            if (fields[fields.Length - 1].Length != 0) throw InvalidChanges();
            var paths = new List<HistoryPath>();
            for (int i = 0; i < fields.Length - 1;)
            {
                string kind = fields[i++];
                if (kind.Length == 0 || i >= fields.Length - 1 || fields[i].Length == 0) throw InvalidChanges();
                string first = fields[i++];
                bool pair = kind.StartsWith("R", StringComparison.Ordinal) || kind.StartsWith("C", StringComparison.Ordinal);
                if (pair && (i >= fields.Length - 1 || fields[i].Length == 0)) throw InvalidChanges();
                paths.Add(new HistoryPath(kind, pair ? fields[i++] : first, pair ? first : null));
            }
            return paths;
        }

        private static InvalidDataException InvalidChanges() => new InvalidDataException("Git returned incomplete history path data.");

        private static string DiffTree(string parent, string commit) =>
            "diff-tree --no-commit-id -r --find-renames --no-color --no-ext-diff --no-textconv --ignore-submodules=none " +
            (parent == null ? "--root " : ObjectId(parent) + " ") + ObjectId(commit);

        private static bool IsLfs(string root, string tip, string path) => tip != null &&
            GitCheckout.LfsPaths(root, tip, new[] { path }).Length != 0;

        public string Diff(string root, string parent, string commit, HistoryPath path)
        {
            ObjectId(commit);
            if (parent != null) ObjectId(parent);
            if ((path.Status != "D" && IsLfs(root, commit, path.Path)) ||
                (path.Status != "A" && IsLfs(root, parent, path.Previous ?? path.Path)))
                return "Git LFS asset · Git stores a pointer to the file content.\n" + path;
            string names = " -- " + Arg(path.Path) + (path.Previous == null ? "" : " " + Arg(path.Previous));
            string attributes = path.Status == "D" ? parent : commit;
            string args = DiffTree(parent, commit);
            string options = LiteralPathspecs + "--attr-source=" + attributes + " ";
            if (Run(root, args + " --numstat -z" + names, CancellationToken.None, gitOptions: options).StartsWith("-\t-\t", StringComparison.Ordinal))
                return "Binary file · no text diff.\n" + path;
            return Run(root, args + " --patch" + names, CancellationToken.None, gitOptions: options, preview: true);
        }
    }
}
