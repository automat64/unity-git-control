using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityGitControl.Core;
using static UnityGitControl.GitCli.GitProcess;

namespace UnityGitControl.GitCli
{
    internal static class GitExternalDiff
    {
        internal static void Open(LocalReview review, string path, string tool)
        {
            if (!review.Paths.Contains(path, StringComparer.Ordinal)) throw new IOException("Select a file in this review.");
            string from = review.Action == LocalAction.Commit ? review.Head : review.Before;
            Compare(review.Root, from == "(initial)" ? null : from, review.After, path, null, false, tool);
        }

        internal static void Open(string root, string parent, string commit, HistoryPath file, string tool) =>
            Compare(root, parent, commit, file.Path, file.Previous, file.Status == "D", tool);

        private static void Compare(string root, string from, string to, string path, string previous, bool deleted, string tool)
        {
            var token = CancellationToken.None;
            from = GitHistory.ObjectId(from ?? Run(root, "hash-object -t tree --stdin", token, input: "").Trim());
            to = GitHistory.ObjectId(to);
            if (GitCheckout.LfsPaths(root, from, new[] { previous ?? path }).Length != 0 ||
                GitCheckout.LfsPaths(root, to, new[] { path }).Length != 0)
                throw new IOException("This is an LFS asset. The external text viewer compares Git text files. Select its metadata to compare importer settings.");

            string comparison = (previous == null ? "--no-renames" : "--find-renames") + " --no-textconv --ignore-submodules=all " +
                from + " " + to + " -- " + Arg(path) + (previous == null ? "" : " " + Arg(previous));
            string attributes = "--attr-source=" + (deleted ? from : to) + " ";
            string stats = Run(root, "diff --no-ext-diff --numstat -z " + comparison, token, gitOptions: attributes);
            if (stats.Length == 0) throw new IOException("There is no file diff for this selection.");
            // A literal path can still match a directory's children in the other revision.
            string[] fields = stats.Split(new[] { '\t' }, 3);
            string names = (previous == null ? path : "\0" + previous + "\0" + path) + "\0";
            if (fields.Length != 3 || fields[2] != names)
                throw new IOException("Git included additional paths in this diff. Inspect the changed paths in the built-in preview.");
            if (stats.StartsWith("-\t-\t", StringComparison.Ordinal)) throw new IOException("This is a binary file. Select a text file or its metadata.");
            if (string.IsNullOrEmpty(tool))
            {
                tool = Run(root, "config --default= --get diff.tool", token).TrimEnd('\r', '\n');
                if (string.IsNullOrWhiteSpace(tool))
                    throw new IOException("Set diff.tool in Git, or choose a viewer under Preferences → Unity Git Control.");
            }
            // Without an index entry Git cannot lend the viewer a matching live working file.
            // Git owns the temporary revisions for the lifetime of the viewer.
            var environment = new Dictionary<string, string> {
                ["GIT_INDEX_FILE"] = Path.Combine(Path.GetTempPath(), "ugc-diff-" + Guid.NewGuid().ToString("N"), "index")
            };
            try
            {
                Run(root, "difftool --no-prompt --trust-exit-code " + Arg("--tool=" + tool) + " " + comparison,
                    token, environment: environment, gitOptions: attributes, finishNaturally: true);
            }
            catch (IOException ex)
            {
                throw new IOException("Git could not complete the external diff. Check the selected viewer's installation, PATH and Git difftool settings.", ex);
            }
        }
    }
}
