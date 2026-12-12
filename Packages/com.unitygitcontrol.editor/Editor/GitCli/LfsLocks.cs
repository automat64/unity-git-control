using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    public sealed class LfsLocks
    {
        private readonly string project;
        private readonly Action<string, string> checkRelease;
        public LfsLocks(string project) { this.project = project; }
        internal LfsLocks(string project, Action<string, string> checkRelease) : this(project) => this.checkRelease = checkRelease;

        private static string Git(string root, string args) => GitProcess.Run(root, args, CancellationToken.None);

        public string[] Remotes() => Git(project, "remote").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        internal (string[] names, string selected) RemoteChoices(string previous)
        {
            string[] names = Remotes();
            // Only choose a default for the first load. Never redirect a stale selection to another server.
            if (previous != null) return (names, names.Contains(previous, StringComparer.Ordinal) ? previous : "");
            string upstream = Git(project, "for-each-ref --format=%(if)%(HEAD)%(then)%(upstream:remotename)%(end) -- refs/heads")
                .Trim('\r', '\n');
            return (names, names.Contains(upstream, StringComparer.Ordinal) ? upstream : names.Length == 1 ? names[0] : "");
        }

        [DataContract] private sealed class Owner { [DataMember(Name = "name")] public string Name { get; set; } }
        [DataContract] private sealed class Entry
        {
            [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
            [DataMember(Name = "path", IsRequired = true)] public string Path { get; set; }
            [DataMember(Name = "owner")] public Owner Owner { get; set; }
        }
        [DataContract] private sealed class Response
        {
            [DataMember(Name = "ours", IsRequired = true)] public Entry[] Ours { get; set; }
            [DataMember(Name = "theirs", IsRequired = true)] public Entry[] Theirs { get; set; }
        }

        public LockSnapshot Read(string remote) => Read(remote, out _);

        private LockSnapshot Read(string remote, out Func<string, string> request)
        {
            if (!Remotes().Contains(remote, StringComparer.Ordinal) || remote.StartsWith("-", StringComparison.Ordinal))
                throw new IOException("Choose a configured Git remote and refresh its locks.");
            var state = new GitStatusReader(project).Read(CancellationToken.None);
            string context = Context(state, remote, out request);
            string verify = "lfs locks --verify " + GitProcess.Arg("--remote=" + remote);
            string json = request(verify + " --json");
            // LFS 3.6 can print an empty JSON result and return success on network or auth errors.
            // Require an independent, successful non-JSON verify with the same paths, IDs and owners.
            string plain = request(verify);
            return new LockSnapshot(state.Root, state.Branch, remote, context, ParseVerifiedLocks(json, plain));
        }

        internal static FileLock[] ParseVerifiedLocks(string json, string plain)
        {
            try
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                var rows = (Response)new DataContractJsonSerializer(typeof(Response)).ReadObject(stream);
                var locks = rows.Ours.Select(e => Convert(e, true)).Concat(rows.Theirs.Select(e => Convert(e, false))).ToArray();
                var byId = locks.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
                if (locks.Select(entry => entry.Path).Distinct(StringComparer.Ordinal).Count() != locks.Length) throw new FormatException();
                foreach (string line in plain.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var columns = line.Split('\t');
                    if (columns.Length != 3 || !columns[2].StartsWith("ID:", StringComparison.Ordinal)
                        || !byId.TryGetValue(columns[2].Substring(3), out var item)
                        || columns[0].TrimEnd(' ') != (item.Mine ? "O " : "  ") + item.Path
                        || columns[1].TrimEnd(' ') != item.Owner) throw new FormatException();
                    byId.Remove(item.Id);
                }
                if (byId.Count != 0) throw new FormatException();
                return locks;
            }
            catch (Exception ex) when (ex is SerializationException || ex is FormatException || ex is ArgumentException || ex is NullReferenceException)
            {
                throw new IOException("Lock ownership was incomplete or changed during verification. Refresh the selected remote.", ex);
            }
        }

        private static FileLock Convert(Entry entry, bool mine)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id) || string.IsNullOrEmpty(entry.Path)) throw new FormatException();
            return new FileLock(entry.Id, entry.Path, entry.Owner?.Name ?? "", mine);
        }

        private static string Context(RepositoryState state, string remote, out Func<string, string> request)
        {
            // Git LFS routes locks through the push remote. Pin the same settings for verification
            // and mutation without placing authenticated URLs in arguments or the UI snapshot.
            string options = "-c " + GitProcess.Arg("remote.lfspushdefault=" + remote) + " -c " +
                GitProcess.Arg("branch." + state.Branch + ".pushRemote=" + remote) + " ";
            var environment = new Dictionary<string, string>();
            void Pin(string key, string value)
            {
                string variable = "UGC_LOCK_URL_" + environment.Count;
                environment.Add(variable, value);
                options += "--config-env=" + GitProcess.Arg(key + "=" + variable) + " ";
            }
            string prefix = "remote." + remote + ".";
            string pushUrls = Git(state.Root, "remote get-url --push --all -- " + GitProcess.Arg(remote)).TrimEnd('\r', '\n');
            if (string.IsNullOrEmpty(pushUrls) || pushUrls.Contains("\n"))
                throw new IOException("Choose a remote with a single push URL before managing locks.");
            Pin(prefix + "pushurl", pushUrls);
            string endpoints = pushUrls + "\0" +
                string.Join("\n", Git(state.Root, "lfs env").Split('\n').Where(line => line.StartsWith("Endpoint", StringComparison.Ordinal))
                    .OrderBy(line => line, StringComparer.Ordinal));
            foreach (string key in new[] { "lfs.pushurl", "lfs.url", prefix + "lfspushurl", prefix + "lfsurl" })
            {
                string value = Git(state.Root, "config -z --default \"\" --get " + GitProcess.Arg(key)).TrimEnd('\0');
                endpoints += "\0" + value;
                if (value.Length != 0) Pin(key, value);
            }
            request = args => GitProcess.Transfer(state.Root, args, options, environment);
            string config = Path.Combine(state.Root, ".lfsconfig");
            using var hash = SHA256.Create();
            if (File.Exists(config))
            {
                using var stream = File.OpenRead(config);
                endpoints += "\n" + System.Convert.ToBase64String(hash.ComputeHash(stream));
            }
            return state.Head + "/" + System.Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(endpoints)));
        }

        public string Eligibility(LockSnapshot snapshot, string path)
        {
            string arg = GitProcess.Arg(path);
            WorktreeFile.Resolve(snapshot.Root, path);
            string attrs = Git(snapshot.Root, "check-attr -z filter lockable -- " + arg);
            if (attrs != path + "\0filter\0lfs\0" + path + "\0lockable\0set\0")
                return "This path needs filter=lfs and lockable in Git attributes.";
            string tracked = GitProcess.Run(snapshot.Root, "ls-files --stage -z -- " + arg,
                CancellationToken.None, gitOptions: GitProcess.LiteralPathspecs);
            if ((!tracked.StartsWith("100644 ", StringComparison.Ordinal) && !tracked.StartsWith("100755 ", StringComparison.Ordinal))
                || !tracked.EndsWith(" 0\t" + path + "\0", StringComparison.Ordinal) || tracked.Count(c => c == '\0') != 1)
                return "Choose a tracked, regular LFS file without unresolved stages.";
            return null;
        }

        public LockSnapshot Change(LockSnapshot expected, string path, bool acquire)
        {
            var now = Read(expected.Remote, out var request);
            if (now.Root != expected.Root || now.Branch != expected.Branch || now.Context != expected.Context)
                throw new IOException("Repository or endpoint changed. Refresh locks before continuing.");
            WorktreeFile.Resolve(now.Root, path, allowMissing: !acquire);
            string arg = GitProcess.Arg(path);
            var previous = expected.Find(path);
            var current = now.Find(path);
            string remoteArg = GitProcess.Arg("--remote=" + now.Remote);
            string command;
            if (acquire)
            {
                if (current != null || previous != null) throw new IOException("File is already locked. Refresh to inspect its owner.");
                string reason = Eligibility(now, path);
                if (reason != null) throw new IOException(reason);
                command = "lfs lock " + remoteArg + " -- " + arg;
            }
            else
            {
                if (current == null || !current.Mine || previous?.Mine != true || current.Id != previous.Id)
                    throw new IOException("Only the same verified lock owned by you can be released.");
                // Waiting for the Editor can take time. Recheck disk and endpoint state afterwards.
                checkRelease?.Invoke(Git(project, "rev-parse --show-prefix").TrimEnd('\r', '\n'), path);
                string Inspect(string args) => GitProcess.Run(now.Root, args + " -- " + arg,
                    CancellationToken.None, gitOptions: GitProcess.LiteralPathspecs);
                if (Inspect("ls-files -v -z").Split('\0').Any(e => e.Length != 0 && (e[0] == 'S' || char.IsLower(e[0]))))
                    throw new IOException("Git hides changes to this file. Review skip-worktree or assume-unchanged with Git before releasing its lock.");
                if (Inspect("status --porcelain=v1 -z").Length != 0)
                    throw new IOException("Commit or set aside changes to this file before releasing its lock.");
                command = "lfs unlock " + remoteArg + " " + GitProcess.Arg("--id=" + current.Id);
            }
            // Either server response can be slow. Never send an ID after its repository or
            // endpoint changed while the request was in flight, even if ownership still matches.
            var state = new GitStatusReader(project).Read(CancellationToken.None);
            if (state.Root != now.Root || state.Branch != now.Branch || Context(state, now.Remote, out _) != now.Context)
                throw new IOException("Repository or endpoint changed. Refresh locks before continuing.");
            request(command);
            var after = Read(expected.Remote);
            if (after.Root != now.Root || after.Context != now.Context || after.Branch != now.Branch ||
                (acquire ? after.Find(path)?.Mine != true : after.Find(path)?.Id == current.Id))
                throw new IOException("The server did not confirm the requested change. Refresh locks and inspect ownership.");
            return after;
        }
    }
}
