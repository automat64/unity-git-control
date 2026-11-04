using System;
using System.IO;
using System.Threading;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    // One instance per cache. Reads are serialized by RepositoryCache.
    public sealed class GitStatusReader
    {
        private readonly string project, executable;
        private string lastOutput;
        private RepositoryState lastState;

        public GitStatusReader(string project, string executable = "git")
        {
            this.project = project;
            this.executable = executable;
        }

        public RepositoryState Read(CancellationToken token)
        {
            var location = Run(project, "rev-parse --show-toplevel --absolute-git-dir --show-prefix", token)
                .Replace("\r\n", "\n").Split('\n');
            if (location.Length < 3 || !Directory.Exists(location[0]))
                throw new IOException("Git could not identify the project working tree.");
            string root = location[0];
            string operation = Operation(location[1]);
            string status = Run(root, "status --porcelain=v2 --branch --no-ahead-behind --find-renames -z --untracked-files=all --ignore-submodules=none", token);
            if (lastState != null && lastState.Root == root && lastState.ProjectPrefix == location[2]
                && lastOutput == status && lastState.Operation == operation)
                return lastState;
            lastState = PorcelainStatus.Parse(status, root, location[2], operation);
            lastOutput = status;
            return lastState;
        }

        internal static string Operation(string dir)
        {
            if (Directory.Exists(Path.Combine(dir, "rebase-merge")) || Directory.Exists(Path.Combine(dir, "rebase-apply"))) return "Rebase / apply";
            if (File.Exists(Path.Combine(dir, "MERGE_HEAD"))) return "Merge";
            if (File.Exists(Path.Combine(dir, "CHERRY_PICK_HEAD"))) return "Cherry-pick";
            if (File.Exists(Path.Combine(dir, "REVERT_HEAD"))) return "Revert";
            if (Directory.Exists(Path.Combine(dir, "sequencer"))) return "Sequenced operation";
            if (File.Exists(Path.Combine(dir, "BISECT_START"))) return "Bisect";
            return null;
        }

        private string Run(string directory, string arguments, CancellationToken token) =>
            GitProcess.Run(directory, arguments, token, executable);
    }
}
