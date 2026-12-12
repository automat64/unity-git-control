using System;
using System.Collections.Generic;
using System.IO;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    internal static class GitSetup
    {
        internal const string CommitIdentityName = "Commit identity";

        internal static IReadOnlyList<SetupCheck> Inspect(Func<string, string> git)
        {
            var checks = new List<SetupCheck>();
            bool Probe(string name, Func<SetupCheck> inspect)
            {
                try { checks.Add(inspect()); }
                catch (IOException ex) { checks.Add(new SetupCheck(name, SetupStatus.Blocked, ex.Message)); }
                return checks[checks.Count - 1].Status != SetupStatus.Blocked;
            }

            if (!Probe("Git", () =>
            {
                GitProcess.RequireSupportedVersion(git("version"));
                return new SetupCheck("Git", SetupStatus.Ready, "Supported Git executable found.");
            })) return checks;
            if (!Probe("Working tree", () =>
            {
                git("rev-parse --show-toplevel");
                return new SetupCheck("Working tree", SetupStatus.Ready, "Unity project is inside a Git working tree.");
            })) return checks;

            Probe(CommitIdentityName, () => CommitIdentity(git));
            Probe("Remote", () => string.IsNullOrWhiteSpace(git("remote"))
                ? new SetupCheck("Remote", SetupStatus.Advisory, "Local work is available. To synchronize, add a remote with git remote add origin <clone-url>.")
                : new SetupCheck("Remote", SetupStatus.Ready, "A remote is configured. Inspect its branch in Incoming / Outgoing."));
            Probe("Git LFS", () =>
            {
                try { git("lfs version"); }
                catch (IOException)
                {
                    return new SetupCheck("Git LFS", SetupStatus.Advisory, "Could not run git lfs version. Install Git LFS if the project uses LFS assets or locks.");
                }
                if (!GitCheckout.CanHydrate(git("config --default= --get filter.lfs.process").TrimEnd('\r', '\n')))
                    return new SetupCheck("Git LFS", SetupStatus.Advisory, "LFS checkout is disabled. For LFS assets, check git lfs install --local and the skip-smudge settings.");
                return new SetupCheck("Git LFS", SetupStatus.Ready, "Git LFS is installed and its checkout filter is enabled.");
            });
            return checks;
        }

        internal static SetupCheck CommitIdentity(Func<string, string> git)
        {
            bool name = !string.IsNullOrWhiteSpace(git("config --default= --get user.name"));
            bool email = !string.IsNullOrWhiteSpace(git("config --default= --get user.email"));
            bool usable;
            try { usable = Complete(git("var GIT_AUTHOR_IDENT")) && Complete(git("var GIT_COMMITTER_IDENT")); }
            catch (GitIdentityException) { usable = false; }
            if (name && email && usable)
                return new SetupCheck(CommitIdentityName, SetupStatus.Ready, "Git resolved an author and committer name and email.");

            var details = new List<string>();
            if (!name) details.Add("Missing user.name. Set it for this repository with git config --local user.name \"Your Name\".");
            if (!email) details.Add("Missing user.email. Set it for this repository with git config --local user.email \"you@example.com\".");
            if (!usable) details.Add("Git needs a complete author and committer for a commit. Check author/committer overrides if configured.");
            else details.Add("Git currently resolves both identities through other settings or defaults. You can commit.");
            return new SetupCheck(CommitIdentityName, usable ? SetupStatus.Advisory : SetupStatus.Blocked, string.Join(" ", details));
        }

        // Git can successfully print an ident with an empty <> email. Keep all personal values out of the report.
        private static bool Complete(string ident)
        {
            int open = ident.LastIndexOf('<');
            int close = ident.IndexOf('>', open + 1);
            return open > 0 && close > open + 1 && !string.IsNullOrWhiteSpace(ident.Substring(0, open)) &&
                !string.IsNullOrWhiteSpace(ident.Substring(open + 1, close - open - 1));
        }
    }

    internal sealed class GitIdentityException : IOException
    {
        internal GitIdentityException() : base("Check your Git author and committer name and email, then start a fresh review.") { }
    }
}
