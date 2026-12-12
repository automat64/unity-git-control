using System;
using System.IO;
using System.Linq;
using System.Threading;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    internal static class GitCheckout
    {
        private static string Git(string root, string args, string input = null) =>
            GitProcess.Run(root, args, CancellationToken.None, input: input).TrimEnd('\r', '\n');

        internal static string[] ChangedPaths(string root, string from, string to) =>
            Git(root, "diff --name-only --no-renames --ignore-submodules=none -z " + from + " " + to + " --")
                .Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);

        internal static void RequireVisibleChanges(string root)
        {
            var entries = Git(root, "ls-files -v -z").Split('\0');
            if (entries.Any(e => e.Length > 0 && (e[0] == 'S' || char.IsLower(e[0]))))
                throw new IOException("Git hides changes for skip-worktree or assume-unchanged entries. Review these entries with Git before checkout.");
        }

        internal static string[] ProjectChanges(RepositoryState local, string tip)
        {
            string version = local.ProjectPrefix + "ProjectSettings/ProjectVersion.txt";
            string manifest = local.ProjectPrefix + "Packages/manifest.json";
            var entries = GitProcess.Run(local.Root, "ls-tree -z " + tip + " -- " + GitProcess.Arg(version) + " " + GitProcess.Arg(manifest),
                CancellationToken.None, gitOptions: GitProcess.LiteralPathspecs).Split('\0');
            bool RegularFile(string path) => entries.Any(e => e.EndsWith("\t" + path, StringComparison.Ordinal) &&
                (e.StartsWith("100644 blob ", StringComparison.Ordinal) || e.StartsWith("100755 blob ", StringComparison.Ordinal)));
            if (!RegularFile(version) || !RegularFile(manifest))
                throw new IOException("The destination does not contain this Unity project's version and package manifest.");
            var paths = ChangedPaths(local.Root, local.Head, tip);
            if (paths.Contains(version, StringComparer.OrdinalIgnoreCase))
                throw new IOException("The target changes the Unity project version. Close the Editor and update the project with Git.");
            return paths;
        }

        internal static string[] LfsPaths(string root, string tip, string[] paths)
        {
            if (paths.Length == 0) return Array.Empty<string>();
            string[] attributes = Git(root, "check-attr --source=" + tip + " -z --stdin filter",
                string.Join("\0", paths) + "\0").Split('\0');
            var matches = new System.Collections.Generic.List<string>();
            for (int i = 0; i + 2 < attributes.Length; i += 3)
                if (attributes[i + 2] == "lfs") matches.Add(attributes[i]);
            return matches.ToArray();
        }

        internal static void RequireLfsFilter(string root)
        {
            if (!CanHydrate(Git(root, "config --default= --get filter.lfs.process")))
                throw new IOException("Enable Git LFS checkout in this repository before changing LFS assets.");
        }

        internal static bool CanHydrate(string filter)
        {
            string skip = Environment.GetEnvironmentVariable("GIT_LFS_SKIP_SMUDGE");
            return !string.IsNullOrWhiteSpace(filter) && !filter.Contains("--skip") &&
                (string.IsNullOrEmpty(skip) || skip == "0" || string.Equals(skip, "false", StringComparison.OrdinalIgnoreCase));
        }

        internal static void VerifyHydrated(string root, string[] lfsPaths)
        {
            foreach (string path in lfsPaths)
            {
                var file = new FileInfo(Path.Combine(root, path));
                if (!file.Exists || file.Length > 1024) continue;
                using var contents = file.OpenText();
                if (contents.ReadLine() == "version https://git-lfs.github.com/spec/v1")
                    throw new IOException("Checkout updated the branch, but an LFS pointer remains on disk. Check LFS filters and hydrate " + path + " with Git LFS.");
            }
        }
    }
}
