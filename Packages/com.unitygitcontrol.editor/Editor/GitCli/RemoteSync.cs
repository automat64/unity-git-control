using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityGitControl.Core;
using static UnityGitControl.GitCli.GitProcess;
using static UnityGitControl.GitCli.GitCheckout;

namespace UnityGitControl.GitCli
{
    public sealed class RemoteSync
    {
        private readonly GitStatusReader reader;
        private SyncComparison last;

        public RemoteSync(string project)
        {
            reader = new GitStatusReader(project);
        }

        private static string Git(string root, string args) =>
            GitProcess.Run(root, args, CancellationToken.None).TrimEnd('\r', '\n');

        public SyncComparison Inspect(string remote = null, string branch = null) =>
            InspectLocalRefs(remote, branch, null, CancellationToken.None);

        internal SyncComparison InspectLocalRefs(string remote, string branch, RepositoryState cachedState, CancellationToken token)
        {
            bool followUpstream = remote == null && branch == null;
            var local = cachedState ?? reader.Read(token);
            string Read(string args) => Run(local.Root, args, token).TrimEnd('\r', '\n');
            var remotes = Read("remote").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string[] upstream = Read("for-each-ref --format=%(upstream:remotename)%00%(upstream:remoteref)%00%(upstream) -- "
                + Arg("refs/heads/" + local.Branch)).Split('\0');
            bool configured = upstream.Length == 3 && remotes.Contains(upstream[0])
                && upstream[1].StartsWith("refs/heads/", StringComparison.Ordinal);
            if (remote == null && configured) { remote = upstream[0]; branch = upstream[1].Substring(11); }
            string tracking = null, tip = null, endpoints = null, incoming = "", outgoing = "";
            int ahead = 0, behind = 0;
            bool canPush = false;
            if (!string.IsNullOrEmpty(remote) && !string.IsNullOrEmpty(branch))
            {
                if (!remotes.Contains(remote) || remote.StartsWith("-", StringComparison.Ordinal) || remote.Contains(":")
                    || remote.Contains("\\") || remote.StartsWith("/", StringComparison.Ordinal) || remote.Split('/').Any(s => s == "." || s == ".."))
                    throw new IOException("Choose a configured remote name.");
                Read("check-ref-format " + Arg("refs/heads/" + branch));
                bool isUpstream = configured && upstream[0] == remote && upstream[1] == "refs/heads/" + branch;
                if (!isUpstream)
                {
                    string mapping = Read("config --get-all " + Arg("remote." + remote + ".fetch")).TrimStart('+');
                    if (mapping != "refs/heads/*:refs/remotes/" + remote + "/*" &&
                        mapping != "refs/heads/" + branch + ":refs/remotes/" + remote + "/" + branch)
                        throw new IOException("This remote uses custom fetch mappings. Select its configured upstream or fetch with Git.");
                }
                tracking = isUpstream ? upstream[2] : "refs/remotes/" + remote + "/" + branch;
                if (!tracking.StartsWith("refs/remotes/" + remote + "/", StringComparison.Ordinal) || tracking.EndsWith("/HEAD", StringComparison.Ordinal))
                    throw new IOException("Choose a remote branch with a dedicated remote-tracking ref.");
                Read("check-ref-format " + Arg(tracking));
                string fetchUrl = Read("remote get-url --all -- " + Arg(remote));
                string pushUrl = Read("remote get-url --push --all -- " + Arg(remote));
                using (var sha = SHA256.Create())
                    endpoints = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(fetchUrl + "\0" + pushUrl)));
                canPush = fetchUrl == pushUrl && !pushUrl.Contains("\n");
                foreach (string line in Read("for-each-ref --format=%(refname)%00%(objectname)%00%(symref) -- " + Arg(tracking)).Split('\n'))
                {
                    var fields = line.TrimEnd('\r').Split('\0');
                    if (fields.Length != 3 || fields[0] != tracking) continue;
                    if (fields[2].Length != 0) throw new IOException("Choose a remote branch instead of a symbolic ref.");
                    tip = fields[1];
                }
                if (tip != null && local.Head != "(initial)")
                {
                    if (last != null && last.Local == local && last.TrackingRef == tracking && last.Tip == tip
                        && last.Remote == remote && last.Branch == branch && last.EndpointIdentity == endpoints
                        && last.Remotes.SequenceEqual(remotes) && last.FollowUpstream == followUpstream)
                        return last;
                    var counts = Read("rev-list --left-right --count " + local.Head + "..." + tip).Split('\t');
                    ahead = int.Parse(counts[0]); behind = int.Parse(counts[1]);
                    incoming = Describe(Read, local.Head, tip, behind);
                    outgoing = Describe(Read, tip, local.Head, ahead);
                }
            }
            last = new SyncComparison(local, remotes, remote, branch, tracking, tip, endpoints, followUpstream,
                canPush, ahead, behind, incoming, outgoing);
            return last;
        }

        private static string Describe(Func<string, string> read, string from, string to, int count)
        {
            if (count == 0) return "";
            string range = from + ".." + to;
            string commits = read("log --no-color --max-count=50 --format=%h%x20%s " + range + " --");
            string[] paths = read("log --max-count=50 --diff-merges=first-parent --format= --name-only --no-renames -z " + range + " --")
                .Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();
            return (count > 50 ? "Latest 50 of " + count + "\n" : "") + commits +
                (paths.Length == 0 ? "" : "\n\nPaths in listed commits\n" + string.Join("\n", paths.Take(200))) +
                (paths.Length > 200 ? "\n… " + (paths.Length - 200) + " more paths" : "");
        }

        private SyncComparison Current(SyncComparison expected)
        {
            if (expected?.TrackingRef == null) throw new IOException("Select and inspect a remote branch first.");
            var current = expected.FollowUpstream ? Inspect() : Inspect(expected.Remote, expected.Branch);
            if (!expected.SameTarget(current)) throw new IOException("The branch, commit or remote changed. Inspect the target again.");
            return current;
        }

        public SyncComparison Fetch(SyncComparison expected)
        {
            var c = Current(expected);
            string refspec = "+refs/heads/" + c.Branch + ":" + c.TrackingRef;
            Transfer(c.Local.Root, "fetch --no-tags --no-prune --no-recurse-submodules --refmap= -- " + Arg(c.Remote) + " " + Arg(refspec));
            return Current(expected);
        }

        public string Push(SyncComparison expected)
        {
            var c = Current(expected);
            RequireBranch(c);
            if (!c.CanPushEndpoint || Git(c.Local.Root, "config --type=bool --default=false --get " + Arg("remote." + c.Remote + ".mirror")) == "true")
                throw new IOException("This target uses separate push URLs or mirroring. Review its push policy with Git.");
            if (c.Tip != expected.Tip) throw new IOException("Remote-tracking state changed. Inspect the target before pushing.");
            string dest = "refs/heads/" + c.Branch;
            string shortHead = c.Local.Head.Substring(0, 8);
            try
            {
                UploadLfs(c);
                if (Current(expected).Tip != expected.Tip)
                    throw new IOException("The remote-tracking tip changed during push preparation. Inspect the target again.");
                Transfer(c.Local.Root, "push --porcelain --no-force --no-follow-tags --recurse-submodules=no -- " +
                    Arg(c.Remote) + " " + Arg(c.Local.Head + ":" + dest));
            }
            catch (IOException ex)
            {
                throw new IOException("Push did not confirm synchronization. Local commit " + shortHead + " is preserved. " + ex.Message, ex);
            }
            string remoteHead;
            try { remoteHead = Transfer(c.Local.Root, "ls-remote --refs -- " + Arg(c.Remote) + " " + Arg(dest)).TrimEnd('\r', '\n'); }
            catch (IOException ex) { throw new IOException("Push returned success, but remote verification failed. Fetch to check its result.", ex); }
            if (remoteHead != c.Local.Head + "\t" + dest) throw new IOException("The remote tip differs after push. Fetch to reconcile.");
            return "Pushed " + shortHead + " to " + c.Remote + "/" + c.Branch + ".";
        }

        private static void UploadLfs(SyncComparison c)
        {
            // Let LFS walk outgoing history even when the last LFS asset and its
            // attribute rule were removed at the tip, or no pre-push hook exists.
            try { Git(c.Local.Root, "lfs version"); }
            catch (IOException)
            {
                if (HasOutgoingLfsPointers(c))
                    throw new IOException("Install Git LFS before pushing commits that reference LFS objects.");
                return;
            }
            Transfer(c.Local.Root, "lfs push " + Arg(c.Remote) + " " + c.Local.Head, "-c lfs.allowincompletepush=false ");
        }

        internal static bool HasOutgoingLfsPointers(SyncComparison c)
        {
            // Plain Git installations can still push. Check the pointer OID line
            // so that replacing one pointer with another also counts.
            string range = c.Tip == null ? c.Local.Head : c.Tip + ".." + c.Local.Head;
            return Git(c.Local.Root, "log --format=%H -1 --root --diff-merges=first-parent --no-renames " +
                "--no-ext-diff --no-textconv --text -G\"^oid sha256:[0-9a-f]{64}$\" --no-patch " + range + " --").Length != 0;
        }

        private static void RequireBranch(SyncComparison c)
        {
            if (c.Local.Head == "(initial)" || c.Local.Branch == "(detached)")
                throw new IOException("Check out a local branch with a commit before synchronizing.");
            if (c.Local.Operation != null || c.Local.Groups.Any(g => g.Members.Any(p => p.Conflict)))
                throw new IOException("Finish the current Git operation or resolve conflicts before synchronizing.");
        }

        private static void RequireClean(SyncComparison c)
        {
            RequireBranch(c);
            if (c.Local.Groups.Count != 0) throw new IOException("Pull requires a clean index and working tree, including untracked files. Review Changes.");
            RequireVisibleChanges(c.Local.Root);
        }

        public SyncComparison PreparePull(SyncComparison expected)
        {
            RequireClean(Current(expected));
            var c = Fetch(expected);
            RequireClean(c);
            if (c.Tip == null) throw new IOException("No fetched remote branch is available.");
            if (c.Behind > 0 && c.Ahead > 0) throw new IOException("Branches have diverged. Reconcile the histories externally before pulling.");
            return c;
        }

        public (string[] paths, string[] lfsPaths) PrepareCheckout(SyncComparison c)
        {
            string[] paths = ProjectChanges(c.Local, c.Tip);
            var lfsPaths = LfsPaths(c.Local.Root, c.Tip, paths);
            if (lfsPaths.Length != 0)
            {
                RequireLfsFilter(c.Local.Root);
                Transfer(c.Local.Root, "lfs fetch " + Arg(c.Remote) + " " + c.Tip);
            }
            return (paths, lfsPaths);
        }

        public string FastForward(SyncComparison prepared, string[] lfsPaths)
        {
            // Direct callers have no Editor checkout plan. Validate the same immutable destination.
            ProjectChanges(prepared.Local, prepared.Tip);
            return FastForward(prepared, lfsPaths, () => { });
        }

        internal string FastForward(SyncComparison prepared, string[] lfsPaths, Action beforeWrite)
        {
            beforeWrite();
            var c = Current(prepared);
            RequireClean(c);
            if (c.Tip == null || c.Tip != prepared.Tip || c.Ahead != 0 || c.Behind == 0)
                throw new IOException("The reviewed fast-forward is no longer available. Fetch and inspect again.");
            try
            {
                Run(c.Local.Root, "merge --ff-only --no-autostash --no-squash --commit --no-edit --no-overwrite-ignore -- " + c.Tip, CancellationToken.None, gitOptions: "-c submodule.recurse=false -c filter.lfs.required=true ", finishNaturally: true);
            }
            catch (IOException ex)
            {
                throw new IOException("Fast-forward checkout did not finish cleanly. Inspect HEAD and Changes before retrying.", ex);
            }
            var actual = reader.Read(CancellationToken.None);
            if (actual.Branch != prepared.Local.Branch || actual.Head != prepared.Tip)
                throw new IOException("Git returned from pull but HEAD differs. Inspect history and Changes before retrying.");
            string result = "Fast-forwarded " + actual.Branch + " to " + actual.Head.Substring(0, 8) + ".";
            VerifyHydrated(prepared.Local.Root, lfsPaths);
            if (actual.Groups.Count != 0)
            {
                var remaining = actual.Groups.Take(10).Select(g => g.DisplayPath +
                    (g.Members.Any(p => p.Submodule?.StartsWith("S", StringComparison.Ordinal) == true) ? " (submodule)" : ""));
                throw new IOException(result + " Changes remain after checkout. Review Pending Changes before continuing.\n" +
                    string.Join("\n", remaining) + (actual.Groups.Count > 10 ? "\n…" : ""));
            }
            return result;
        }
    }
}
