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
            string input = null, IDictionary<string, string> environment = null, string outputFile = null, bool mergeTool = false, string gitOptions = "",
            bool finishNaturally = false)
        {
            token.ThrowIfCancellationRequested();
            var info = StartInfo(directory, executable, gitOptions + arguments, environment);
            if (mergeTool) info.Arguments = arguments;
            int exitCode;
            (string output, string error) streams;
            try
            {
                if (!finishNaturally && Environment.OSVersion.Platform == PlatformID.Win32NT)
                    (exitCode, streams) = WindowsReadProcess.Run(info, token, input, outputFile);
                else
                {
                    using var process = Process.Start(info);
                    // Once a write starts, cancellation and time limits cannot release its guards.
                    // The transport owns network inactivity detection, including Git LFS timeouts.
                    var io = Exchange(process.StandardInput.BaseStream, process.StandardOutput, process.StandardError, input, outputFile);
                    process.WaitForExit();
                    streams = io.GetAwaiter().GetResult();
                    exitCode = process.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                if (mergeTool) throw new IOException("Cannot start UnityYAMLMerge from the active Editor installation.", ex);
                throw new IOException("Cannot start Git. Check that Git for Windows is installed and on the Editor's PATH.", ex);
            }
            if (exitCode != 0)
            {
                if (mergeTool) throw new IOException("UnityYAMLMerge could not resolve the file (exit " + exitCode + "). Resolve it manually; Git still has the conflict inputs.");
                string detail = streams.error ?? "";
                if (arguments.StartsWith("lfs lock", StringComparison.Ordinal) || arguments.StartsWith("lfs unlock", StringComparison.Ordinal))
                {
                    string reason = detail.ToLowerInvariant();
                    if (reason.Contains("not implemented") || reason.Contains("does not support") || reason.Contains("locking support") || reason.Contains("501"))
                        throw new IOException("This endpoint does not support Git LFS locking.");
                    if (reason.Contains("forbidden") || reason.Contains("authenticat") || reason.Contains("permission") || reason.Contains("credentials") || reason.Contains("401") || reason.Contains("403"))
                        throw new IOException("LFS access denied. Check the selected remote and authenticate using your Git credentials.");
                    if (reason.Contains("already locked") || reason.Contains("409"))
                        throw new IOException("Another lock already exists for this path. Refresh ownership before continuing.");
                    throw new IOException("LFS lock service unavailable. Check Git LFS, connectivity and the selected remote.");
                }
                if (detail.Contains("not a git repository"))
                    throw new IOException("This Unity project is outside a Git working tree. Open a version-controlled project and refresh.");
                if (detail.Contains("dubious ownership"))
                    throw new IOException("Git rejected this repository's ownership. Review its ownership in Git, then refresh.");
                if (detail.Contains("UGC_REVIEW_CHANGED")) throw new IOException("Repository changed during commit. A fresh review is required.");
                if (detail.Contains("Authentication failed") || detail.Contains("terminal prompts disabled") || detail.Contains("Permission denied"))
                    throw new IOException("Git authentication or access failed. Authenticate with your Git credential helper or SSH client, then retry.");
                if (arguments.StartsWith("push ", StringComparison.Ordinal))
                    throw new IOException("The remote rejected the update or the connection failed. Fetch and check the remote branch and permissions.");
                if (arguments.StartsWith("fetch ", StringComparison.Ordinal) || arguments.StartsWith("ls-remote ", StringComparison.Ordinal))
                    throw new IOException("Could not read the remote branch. Check connectivity, credentials and the selected remote branch.");
                if (arguments.StartsWith("lfs ", StringComparison.Ordinal))
                    throw new IOException("Git LFS transfer failed. Check the LFS installation, endpoint, credentials and object availability.");
                if (detail.Contains("index.lock")) throw new IOException("Git could not lock the index. Wait for the other operation, refresh and review again.");
                if (detail.Contains("identity unknown") || detail.Contains("auto-detect email"))
                    throw new IOException("Set your Git user.name and user.email, then start a fresh review.");
                throw new IOException("Git " + arguments.Split(' ')[0] + " failed (exit " + exitCode + "). Check repository state, identity and hook output in a terminal, then review again.");
            }
            return streams.output ?? throw new IOException("Git output exceeded the display limit. Inspect large changes with Git before retrying.");
        }

        internal static async Task<(string output, string error)> Exchange(Stream stdin, StreamReader stdout, StreamReader stderr,
            string input, string outputFile)
        {
            var output = outputFile == null ? Drain(stdout, 32 * 1024 * 1024) : CopyBlob(stdout.BaseStream, outputFile);
            var error = Drain(stderr, 4096);
            try
            {
                using (stdin)
                {
                    if (input != null)
                    {
                        var bytes = Encoding.UTF8.GetBytes(input);
                        await stdin.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                    }
                }
            }
            finally { await Task.WhenAll(output, error).ConfigureAwait(false); }
            return (output.Result, error.Result);
        }

        internal static string Transfer(string directory, string arguments, string gitOptions = "")
        {
            // Supply a fallback for Git HTTP while preserving configured values and URL-specific overrides.
            // LFS and SSH have their own transport configuration.
            string HttpSetting(string key, string fallback) => Arg(key + "=" +
                Run(directory, "config --default=" + fallback + " --get " + key, CancellationToken.None).TrimEnd('\r', '\n'));
            string options = "-c " + HttpSetting("http.lowSpeedLimit", "1") + " -c " +
                HttpSetting("http.lowSpeedTime", "120") + " " + gitOptions;
            return Run(directory, arguments, CancellationToken.None, gitOptions: options, finishNaturally: true);
        }

        internal static string Arg(string value)
        {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                result.Append('\\', c == '"' ? 2 * slashes + 1 : slashes);
                slashes = 0;
                result.Append(c);
            }
            return result.Append('\\', 2 * slashes).Append('"').ToString();
        }

        internal static ProcessStartInfo StartInfo(string directory, string executable, string arguments,
            IDictionary<string, string> environment = null)
        {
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
            info.EnvironmentVariables["GCM_INTERACTIVE"] = "Never";
            if (environment != null)
                foreach (var entry in environment) info.EnvironmentVariables[entry.Key] = entry.Value;
            return info;
        }

        private static async Task<string> CopyBlob(Stream stream, string path)
        {
            using var source = stream;
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await source.CopyToAsync(file).ConfigureAwait(false);
            return "";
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
