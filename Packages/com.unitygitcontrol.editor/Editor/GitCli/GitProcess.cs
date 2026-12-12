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
        internal const int PreviewLimit = 64000;
        // Git exports this option as GIT_LITERAL_PATHSPECS=1. Scope it to package
        // pathspecs so hooks can use their own patterns in nested Git commands.
        internal const string LiteralPathspecs = "--literal-pathspecs ";
        private const string ChangedMarker = "UGC_REVIEW_CHANGED";
        private static readonly HashSet<string> supportedExecutables = new HashSet<string>(StringComparer.Ordinal);

        internal static string Run(string directory, string arguments, CancellationToken token, string executable = "git",
            string input = null, IDictionary<string, string> environment = null, string outputFile = null, bool mergeTool = false, string gitOptions = "",
            bool finishNaturally = false, bool preview = false, bool network = false)
        {
            token.ThrowIfCancellationRequested();
            if (!mergeTool)
                EnsureSupported(executable, () => Execute(StartInfo(directory, executable, "--version", rawArguments: true), "version", token));
            token.ThrowIfCancellationRequested();
            var info = StartInfo(directory, executable, gitOptions + arguments, environment, rawArguments: mergeTool);
            return Execute(info, arguments, token, input, outputFile, mergeTool, finishNaturally, preview, network);
        }

        internal static void EnsureSupported(string executable, Func<string> readVersion)
        {
            lock (supportedExecutables)
            {
                if (supportedExecutables.Contains(executable)) return;
                RequireSupportedVersion(readVersion());
                supportedExecutables.Add(executable);
            }
        }

        internal static void RequireSupportedVersion(string version)
        {
            const string prefix = "git version ";
            string[] parts = version.StartsWith(prefix, StringComparison.Ordinal)
                ? version.Substring(prefix.Length).Trim().Split('.') : Array.Empty<string>();
            if (parts.Length < 2 || !int.TryParse(parts[0], out int major) || !int.TryParse(parts[1], out int minor) ||
                major < 2 || (major == 2 && minor < 48))
                throw new IOException("Unity Git Control requires Git for Windows 2.48 or newer. Update Git on the Editor's PATH and refresh.");
        }

        private static string Execute(ProcessStartInfo info, string arguments, CancellationToken token,
            string input = null, string outputFile = null, bool mergeTool = false, bool finishNaturally = false,
            bool preview = false, bool network = false)
        {
            int exitCode;
            (string output, string error) streams;
            try
            {
                if (!finishNaturally && Environment.OSVersion.Platform == PlatformID.Win32NT)
                    (exitCode, streams) = WindowsReadProcess.Run(info, token, input, outputFile, preview);
                else
                {
                    using var process = Process.Start(info);
                    // Once a write starts, cancellation and time limits cannot release its guards.
                    // The transport owns network inactivity detection, including Git LFS timeouts.
                    var io = Exchange(process.StandardInput.BaseStream, process.StandardOutput, process.StandardError, input, outputFile, preview);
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
                string detail = streams.error;
                if (detail.Contains(ChangedMarker)) throw new IOException("Repository changed during commit. A fresh review is required.");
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
                if (detail.Contains("not a git repository") || detail.Contains("must be run in a work tree"))
                    throw new IOException("No Git working tree found for this Unity project. Open the project in a clone, or run git init in the intended project root and refresh.");
                if (detail.Contains("dubious ownership"))
                    throw new IOException("Git rejected this repository's ownership. Review its ownership in Git, then refresh.");
                if (network && (detail.Contains("Authentication failed") || detail.Contains("terminal prompts disabled") || detail.Contains("Permission denied (publickey")))
                    throw new IOException("Git authentication or access failed. Authenticate with your Git credential helper or SSH client, then retry.");
                if (arguments.StartsWith("push ", StringComparison.Ordinal))
                    throw new IOException("The remote rejected the update or the connection failed. Fetch and check the remote branch and permissions.");
                if (arguments.StartsWith("fetch ", StringComparison.Ordinal) || arguments.StartsWith("ls-remote ", StringComparison.Ordinal))
                    throw new IOException("Could not read the remote branch. Check connectivity, credentials and the selected remote branch.");
                if (network && arguments.StartsWith("lfs ", StringComparison.Ordinal))
                    throw new IOException("Git LFS transfer failed. Check the LFS installation, endpoint, credentials and object availability.");
                if (detail.Contains("index.lock")) throw new IOException("Git could not lock the index. Wait for the other operation, refresh and review again.");
                if (detail.IndexOf("permission denied", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new IOException("Git could not access a local file. Check file permissions and whether another program has it open.");
                if (detail.Contains("identity unknown") || detail.Contains("auto-detect email") || detail.Contains("empty ident name"))
                    throw new GitIdentityException();
                throw new IOException("Git " + arguments.Split(' ')[0] + " failed (exit " + exitCode + "). Check repository state, identity and hook output in a terminal, then review again.");
            }
            return streams.output ?? throw new IOException("Git returned more structured data than the package can safely process.");
        }

        internal static async Task<(string output, string error)> Exchange(Stream stdin, StreamReader stdout, StreamReader stderr,
            string input, string outputFile, bool preview = false)
        {
            var output = outputFile == null ? Drain(stdout, preview) : CopyBlob(stdout.BaseStream, outputFile);
            var error = ReadDiagnostics(stderr);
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

        internal static string Transfer(string directory, string arguments, string gitOptions = "",
            IDictionary<string, string> environment = null)
        {
            // Supply a fallback for Git HTTP while preserving configured values and URL-specific overrides.
            // LFS and SSH have their own transport configuration.
            string HttpSetting(string key, string fallback) => Arg(key + "=" +
                Run(directory, "config --default=" + fallback + " --get " + key, CancellationToken.None).TrimEnd('\r', '\n'));
            string options = "-c " + HttpSetting("http.lowSpeedLimit", "1") + " -c " +
                HttpSetting("http.lowSpeedTime", "120") + " " + gitOptions;
            return Run(directory, arguments, CancellationToken.None, environment: environment,
                gitOptions: options, finishNaturally: true, network: true);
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
            IDictionary<string, string> environment = null, bool rawArguments = false)
        {
            var info = new ProcessStartInfo(executable, rawArguments ? arguments : "--no-optional-locks -c core.fsmonitor=false " + arguments)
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

        private static async Task<string> ReadDiagnostics(StreamReader stream)
        {
            const int keep = 4096;
            var head = new StringBuilder();
            string tail = "";
            bool changed = false;
            var buffer = new char[keep];
            int count;
            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
            {
                string block = new string(buffer, 0, count);
                // Search across read boundaries before dropping the middle of verbose hook output.
                string window = tail + block;
                changed |= window.Contains(ChangedMarker);
                tail = window.Length <= keep ? window : window.Substring(window.Length - keep);
                head.Append(buffer, 0, Math.Min(count, keep - head.Length));
            }
            return changed ? ChangedMarker : head.ToString() + "\n" + tail;
        }

        private static async Task<string> Drain(StreamReader stream, bool preview)
        {
            var buffer = new char[4096];
            var result = new StringBuilder();
            int limit = preview ? PreviewLimit : 32 * 1024 * 1024;
            bool overflow = false;
            int count;
            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
            {
                int keep = Math.Min(count, limit - result.Length);
                overflow |= keep < count;
                result.Append(buffer, 0, keep);
            }
            if (!overflow) return result.ToString();
            return preview ? "Preview truncated at 64,000 characters.\n\n" + result : null;
        }
    }
}
