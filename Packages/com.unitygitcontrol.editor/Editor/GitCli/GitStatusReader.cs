using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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

        private static string Operation(string dir)
        {
            if (Directory.Exists(Path.Combine(dir, "rebase-merge")) || Directory.Exists(Path.Combine(dir, "rebase-apply"))) return "Rebase / apply";
            if (File.Exists(Path.Combine(dir, "MERGE_HEAD"))) return "Merge";
            if (File.Exists(Path.Combine(dir, "CHERRY_PICK_HEAD"))) return "Cherry-pick";
            if (File.Exists(Path.Combine(dir, "REVERT_HEAD"))) return "Revert";
            if (File.Exists(Path.Combine(dir, "BISECT_START"))) return "Bisect";
            return null;
        }

        private string Run(string directory, string arguments, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var info = new ProcessStartInfo(executable, "--no-optional-locks -c core.fsmonitor=false " + arguments)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            info.EnvironmentVariables["LC_ALL"] = "C";
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            using (var process = new Process { StartInfo = info })
            {
                try { process.Start(); }
                catch (Win32Exception ex)
                {
                    throw new IOException("Cannot start Git. Check that Git for Windows is installed and on the Editor's PATH.", ex);
                }
                try
                {
                    // Assembly reload can unload the polling worker. Signal the actual process
                    // synchronously when the Editor disposes the cache.
                    using var cancellation = token.Register(() => Stop(process));
                    var output = Drain(process.StandardOutput, 32 * 1024 * 1024);
                    var error = Drain(process.StandardError, 4096);
                    var timer = Stopwatch.StartNew();
                    while (!process.WaitForExit(100) || !output.IsCompleted || !error.IsCompleted)
                    {
                        token.ThrowIfCancellationRequested();
                        if (timer.Elapsed.TotalSeconds >= 60)
                            throw new IOException("Git status timed out. Check the repository in a terminal, then refresh.");
                        if (process.HasExited) Thread.Sleep(10);
                    }
                    if (process.ExitCode != 0)
                    {
                        string detail = error.GetAwaiter().GetResult() ?? "";
                        if (detail.Contains("not a git repository"))
                            throw new IOException("This Unity project is outside a Git working tree. Open a version-controlled project and refresh.");
                        if (detail.Contains("dubious ownership"))
                            throw new IOException("Git rejected this repository's ownership. Review its ownership in Git, then refresh.");
                        throw new IOException("Git could not read repository state (exit " + process.ExitCode + "). Check git status in a terminal, then refresh.");
                    }
                    return output.GetAwaiter().GetResult() ?? throw new IOException("Git status exceeded the display limit. Review untracked files and ignore generated directories.");
                }
                finally
                {
                    Stop(process);
                }
            }
        }

        private static void Stop(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { /* Process exited during cleanup. */ }
        }

        private static async Task<string> Drain(StreamReader stream, int limit)
        {
            var buffer = new char[4096];
            var result = new StringBuilder();
            bool overflow = false;
            int count;
            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
            {
                if (result.Length + count > limit) overflow = true;
                if (!overflow) result.Append(buffer, 0, count);
            }
            return overflow ? null : result.ToString();
        }
    }
}
