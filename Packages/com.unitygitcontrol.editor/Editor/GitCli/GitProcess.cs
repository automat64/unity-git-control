using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace UnityGitControl.GitCli
{
    internal static class GitProcess
    {
        internal static string Run(string directory, string arguments, CancellationToken token, string executable = "git",
            string input = null, IDictionary<string, string> environment = null)
        {
            token.ThrowIfCancellationRequested();
            var info = new ProcessStartInfo(executable, "--no-optional-locks --literal-pathspecs -c core.fsmonitor=false " + arguments)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            info.EnvironmentVariables["LC_ALL"] = "C";
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            if (environment != null)
                foreach (var entry in environment) info.EnvironmentVariables[entry.Key] = entry.Value;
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
                    using (var stream = process.StandardInput.BaseStream)
                    {
                        if (input != null)
                        {
                            var bytes = Encoding.UTF8.GetBytes(input);
                            stream.Write(bytes, 0, bytes.Length);
                        }
                    }
                    var timer = Stopwatch.StartNew();
                    while (!process.WaitForExit(100) || !output.IsCompleted || !error.IsCompleted)
                    {
                        token.ThrowIfCancellationRequested();
                        if (timer.Elapsed.TotalSeconds >= 60)
                            throw new IOException("Git timed out. Refresh and inspect the repository before retrying.");
                        if (process.HasExited) Thread.Sleep(10);
                    }
                    if (process.ExitCode != 0)
                    {
                        string detail = error.GetAwaiter().GetResult() ?? "";
                        if (detail.Contains("not a git repository"))
                            throw new IOException("This Unity project is outside a Git working tree. Open a version-controlled project and refresh.");
                        if (detail.Contains("dubious ownership"))
                            throw new IOException("Git rejected this repository's ownership. Review its ownership in Git, then refresh.");
                        if (detail.Contains("UGC_REVIEW_CHANGED")) throw new IOException("Repository changed during commit. A fresh review is required.");
                        if (detail.Contains("index.lock")) throw new IOException("Git could not lock the index. Wait for the other operation, refresh and review again.");
                        if (detail.Contains("identity unknown") || detail.Contains("auto-detect email"))
                            throw new IOException("Set your Git user.name and user.email, then start a fresh review.");
                        throw new IOException("Git " + arguments.Split(' ')[0] + " failed (exit " + process.ExitCode + "). Check repository state, identity and hook output in a terminal, then review again.");
                    }
                    return output.GetAwaiter().GetResult() ?? throw new IOException("Git output exceeded the display limit. Inspect large changes with Git before retrying.");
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
