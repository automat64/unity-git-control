using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    internal static class GuardedCommit
    {
        // Git for Windows runs these hooks with sh. All repository data is passed via
        // environment variables, never interpolated into script source.
        private const string Forward = "#!/bin/sh\nexec \"$UGC_HOOKS/${0##*/}\" \"$@\"\n";
        private const string Guard = @"#!/bin/sh
set -eu
if test ""$1"" = ugc-probe; then printf verified > ""$UGC_RECEIPT""; exit 0; fi
input=$(cat)
if test -x ""$UGC_HOOKS/reference-transaction""; then
    printf '%s\n' ""$input"" | ""$UGC_HOOKS/reference-transaction"" ""$@"" || exit $?
fi
test ""$1"" = prepared || exit 0
reject() { echo UGC_REVIEW_CHANGED >&2; exit 1; }
printf '%s\n' ""$input"" | while read -r old new ref; do
    case ""$ref"" in HEAD|""$UGC_REF"") ;; refs/heads/*) reject ;; *) continue ;; esac
    test ""$(git symbolic-ref -q HEAD)"" = ""$UGC_REF"" || reject
    test ""$(git rev-parse ""$new^{tree}"")"" = ""$UGC_TREE"" || reject
    parents=$(git rev-list --parents -n 1 ""$new"")
    expected=""$new""
    if test -n ""$UGC_PARENT""; then expected=""$new $UGC_PARENT""; fi
    test ""$parents"" = ""$expected"" || reject
    git diff --cached --quiet --no-ext-diff --ignore-submodules=none ""$UGC_TREE"" -- || reject
    printf '%s' ""$new"" > ""$UGC_RECEIPT""
done
";

        internal static string Run(LocalReview review, string message, CancellationToken token)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                throw new IOException("Reviewed commits currently require Git for Windows.");
            string RunGit(string args, CancellationToken cancellation) => GitProcess.Run(review.Root, args, cancellation).TrimEnd('\r', '\n');
            var version = RunGit("version", token).Split(' ')[2].Split('.');
            if (!int.TryParse(version[0], out int major) || !int.TryParse(version[1], out int minor)
                || major < 2 || (major == 2 && minor < 48))
                throw new IOException("Reviewed commits require Git for Windows 2.48 or newer.");
            string hooks = RunGit("rev-parse --path-format=absolute --git-path hooks", token);
            string dir = Path.Combine(Path.GetTempPath(), "ugc-hooks-" + Guid.NewGuid().ToString("N"));
            string receipt = Path.Combine(dir, "approved-commit");
            Directory.CreateDirectory(dir);
            try
            {
                // Use native git commit for author identity, signing and hooks. Forward
                // installed hooks to their original location so relative helper paths work.
                if (Directory.Exists(hooks))
                    foreach (string path in Directory.GetFiles(hooks))
                    {
                        string name = Path.GetFileName(path);
                        if (name == "reference-transaction" || name.EndsWith(".sample", StringComparison.Ordinal)) continue;
                        File.WriteAllText(Path.Combine(dir, name), Forward, new UTF8Encoding(false));
                    }
                File.WriteAllText(Path.Combine(dir, "reference-transaction"), Guard.Replace("\r\n", "\n"), new UTF8Encoding(false));
                var env = new Dictionary<string, string>
                {
                    ["UGC_HOOKS"] = hooks.Replace('\\', '/'),
                    ["UGC_REF"] = "refs/heads/" + review.Branch,
                    ["UGC_PARENT"] = review.Head == "(initial)" ? "" : review.Head,
                    ["UGC_TREE"] = review.Before,
                    ["UGC_RECEIPT"] = receipt.Replace('\\', '/')
                };
                string config = "-c \"core.hooksPath=" + dir.Replace('\\', '/') + "\" ";
                GitProcess.Run(review.Root, config + "hook run reference-transaction -- ugc-probe", token, environment: env, finishNaturally: true);
                if (!File.Exists(receipt) || File.ReadAllText(receipt) != "verified")
                    throw new IOException("Git could not run the commit review guard.");
                File.Delete(receipt);
                try
                {
                    GitProcess.Run(review.Root, config + "commit --file=-",
                        token, input: message + "\n", environment: env, finishNaturally: true);
                }
                catch (IOException) when (File.Exists(receipt) && RunGit("rev-parse HEAD", CancellationToken.None) == File.ReadAllText(receipt)
                    && RunGit("rev-parse HEAD^{tree}", CancellationToken.None) == review.Before)
                {
                    return "Committed locally: " + File.ReadAllText(receipt) + ". Git reported a subsequent error. Inspect hooks and repository state.";
                }
                if (!File.Exists(receipt)) throw new IOException("Commit outcome needs verification. Inspect Git history before retrying.");
                string commit = File.ReadAllText(receipt);
                if (RunGit("rev-parse HEAD", CancellationToken.None) != commit || RunGit("rev-parse HEAD^{tree}", CancellationToken.None) != review.Before)
                    throw new IOException("HEAD changed after commit. Inspect Git history before retrying.");
                return "Committed locally: " + commit;
            }
            finally
            {
                foreach (string file in Directory.GetFiles(dir)) File.Delete(file);
                Directory.Delete(dir);
            }
        }
    }
}
