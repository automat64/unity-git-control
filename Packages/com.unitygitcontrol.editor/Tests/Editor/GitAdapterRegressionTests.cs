using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;
using UnityGitControl.Core;
using UnityGitControl.Editor;
using UnityGitControl.GitCli;

namespace UnityGitControl.Tests
{
    public sealed class GitAdapterRegressionTests
    {
        private string repo;

        [SetUp]
        public void SetUp()
        {
            repo = Path.Combine(Path.GetTempPath(), "ugc-adapter-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(repo);
            Git("init -q -b main");
            Git("config core.hooksPath .git/fixture-hooks");
            Git("config user.name Fixture");
            Git("config user.email test@example.invalid");
            Git("config commit.gpgSign false");
            Git("config core.autocrlf false");
            Git("commit -qm baseline --allow-empty");
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string path in Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories))
                File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(repo, true);
        }

        private string Git(string args, string input = null) =>
            GitProcess.Run(repo, args, CancellationToken.None, input: input, finishNaturally: true).TrimEnd('\r', '\n');

        private void ConfigureCaptureTool()
        {
            Git("config diff.tool ugc-test");
            string capture = "cat \"$LOCAL\" > .git/left && cat \"$REMOTE\" > .git/right && " +
                "if test \"$REMOTE\" != /dev/null; then printf viewer-edit > \"$REMOTE\"; fi";
            Git("config difftool.ugc-test.cmd " + GitProcess.Arg(capture));
        }

        [Test]
        public void RevertRestoresDeletedLfsAssetAndMetadataFromTheIndex()
        {
            const string asset = "Assets/Model [1].fbx";
            string file = Path.Combine(repo, asset);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            Git("lfs install --local --skip-repo");
            File.WriteAllText(Path.Combine(repo, ".gitattributes"), "*.fbx filter=lfs diff=lfs merge=lfs -text\n");
            File.WriteAllBytes(file, new byte[] { 0, 1, 2 });
            File.WriteAllText(file + ".meta", "original metadata");
            Git("add .");
            Git("commit -qm model");
            byte[] staged = { 0, 42, 0, 7, 255 };
            File.WriteAllBytes(file, staged);
            Git("add Assets");
            Assert.That(Git("show " + GitProcess.Arg(":" + asset)), Does.StartWith("version https://git-lfs"));
            File.WriteAllText(Path.Combine(repo, "other.txt"), "staged separately");
            Git("add other.txt");
            File.WriteAllText(Path.Combine(repo, "other.txt"), "unstaged separately");
            string tree = Git("write-tree");
            File.Delete(file);
            File.Delete(file + ".meta");
            var changes = new LocalChanges(repo);
            var review = changes.Review(LocalAction.Revert, new[] { asset }, CancellationToken.None);
            Assert.That(review.Paths, Is.EquivalentTo(new[] { asset, asset + ".meta" }));
            Assert.That(review.Diff, Does.Contain("new file mode"));
            Assert.That(File.Exists(file), Is.False);
            changes.Revert(review, _ => { });
            Assert.That(File.ReadAllBytes(file), Is.EqualTo(staged));
            Assert.That(File.ReadAllText(file + ".meta"), Is.EqualTo("original metadata"));
            Assert.That(Git("write-tree"), Is.EqualTo(tree));
            Assert.That(File.ReadAllText(Path.Combine(repo, "other.txt")), Is.EqualTo("unstaged separately"));
        }

        [TestCase("index")]
        [TestCase("working")]
        [TestCase("recreated")]
        public void RevertRejectsStaleFilesAndIndex(string change)
        {
            string file = Path.Combine(repo, "item.txt");
            File.WriteAllText(Path.Combine(repo, ".gitattributes"), "*.txt text eol=lf\n");
            File.WriteAllText(file, "base\n");
            Git("add .");
            Git("commit -qm base");
            if (change == "recreated") File.Delete(file);
            else File.WriteAllText(file, "edit\n");
            var changes = new LocalChanges(repo);
            var review = changes.Review(LocalAction.Revert, new[] { "item.txt" }, CancellationToken.None);
            if (change == "index")
            {
                File.WriteAllText(Path.Combine(repo, "other"), "external stage");
                Git("add other");
            }
            Assert.Throws<IOException>(() => changes.Revert(review, _ =>
            {
                if (change == "working") File.WriteAllText(file, "edit\r\n"); // Same clean blob, different working bytes.
                if (change == "recreated") File.WriteAllText(file, "new occupant");
            }));
            string expected = change == "index" ? "edit\n" : change == "working" ? "edit\r\n" : "new occupant";
            Assert.That(File.ReadAllText(file), Is.EqualTo(expected));
            if (change == "index") Assert.That(Git("show :other"), Is.EqualTo("external stage"));
            Assert.That(File.Exists(Path.Combine(repo, ".git/index.lock")), Is.False);
        }

        [Test]
        public void RevertPreservesUntrackedFilesAndSupportsUnstageThenRestore()
        {
            string file = Path.Combine(repo, "item.txt");
            var changes = new LocalChanges(repo);
            LocalReview Review(LocalAction action) => changes.Review(action, new[] { "item.txt" }, CancellationToken.None);
            File.WriteAllText(file, "only copy");
            Assert.Throws<IOException>(() => Review(LocalAction.Revert));
            Assert.That(File.ReadAllText(file), Is.EqualTo("only copy"));
            Git("add .");
            Git("commit -qm base");
            Git("rm item.txt");
            Assert.That(() => Review(LocalAction.Revert), Throws.TypeOf<IOException>().With.Message.Contains("unstage"));
            changes.Apply(Review(LocalAction.Unstage), "", false, CancellationToken.None);
            changes.Revert(Review(LocalAction.Revert), _ => { });
            Assert.That(File.ReadAllText(file), Is.EqualTo("only copy"));
            Assert.That(Git("status --porcelain"), Is.Empty);
        }

        [Test]
        public void FailedRevertOfMetadataRestoresTheAlreadyReplacedWorkingAsset()
        {
            const string asset = "Assets/example.txt";
            Directory.CreateDirectory(Path.Combine(repo, "Assets"));
            string file = Path.Combine(repo, asset);
            File.WriteAllText(file, "indexed asset");
            File.WriteAllText(file + ".meta", "indexed meta");
            Git("add .");
            Git("commit -qm base");
            File.WriteAllText(file, "working asset");
            File.WriteAllText(file + ".meta", "working meta");
            var changes = new LocalChanges(repo);
            var review = changes.Review(LocalAction.Revert, new[] { asset }, CancellationToken.None);
            using (File.Open(file + ".meta", FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Throws<IOException>(() => changes.Revert(review, _ => { }));
            Assert.That(File.ReadAllText(file), Is.EqualTo("working asset"));
            Assert.That(File.ReadAllText(file + ".meta"), Is.EqualTo("working meta"));
        }

        private void Captured(string left, string right)
        {
            Assert.That(File.ReadAllText(Path.Combine(repo, ".git/left")), Is.EqualTo(left));
            Assert.That(File.ReadAllText(Path.Combine(repo, ".git/right")), Is.EqualTo(right));
            File.Delete(Path.Combine(repo, ".git/left"));
            File.Delete(Path.Combine(repo, ".git/right"));
        }

        [Test]
        public void ExternalReviewUsesTheSelectedImmutablePathAndPreservesWorkingFiles()
        {
            ConfigureCaptureTool();
            const string path = "Assets/model [a] $draft.asset";
            string file = Path.Combine(repo, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "base");
            File.WriteAllText(file + ".meta", "base-meta");
            Git("add Assets");
            Git("commit -qm original");
            File.WriteAllText(file, "indexed");
            File.WriteAllText(file + ".meta", "indexed-meta");
            Git("add Assets");
            File.WriteAllText(file, "working");
            var changes = new LocalChanges(repo);
            LocalReview Review(LocalAction action) => changes.Review(action, new[] { path }, CancellationToken.None);
            var stage = Review(LocalAction.Stage);
            File.WriteAllText(file, "newer working");
            string index = Git("write-tree");
            GitExternalDiff.Open(stage, path, "");
            Captured("indexed", "working");
            GitExternalDiff.Open(Review(LocalAction.Unstage), path, "");
            Captured("indexed", "base");
            GitExternalDiff.Open(Review(LocalAction.Commit), path + ".meta", "");
            Captured("base-meta", "indexed-meta");
            Assert.That(Git("write-tree"), Is.EqualTo(index));
            Assert.That(File.ReadAllText(file), Is.EqualTo("newer working"));
            Assert.That(File.ReadAllText(file + ".meta"), Is.EqualTo("indexed-meta"), "Viewer edits must target a temporary file.");
            Assert.Throws<IOException>(() => GitExternalDiff.Open(stage, "unselected.txt", ""));
        }

        [Test]
        public void ExternalHistoryShowsRootRenameAndDeletion()
        {
            ConfigureCaptureTool();
            Git("checkout -q --orphan first");
            const string oldPath = "a [1].txt", newPath = "new & renamed.txt";
            const string body = "one\ntwo\nthree\nfour\n";
            File.WriteAllText(Path.Combine(repo, oldPath), body);
            Git("add -- " + GitProcess.Arg(oldPath));
            var initial = new LocalChanges(repo).Review(LocalAction.Commit, new[] { oldPath }, CancellationToken.None);
            GitExternalDiff.Open(initial, oldPath, "ugc-test");
            Captured("", body);
            Git("commit -qm root");
            void ShowHead(string left, string right)
            {
                var tip = Git("rev-parse HEAD");
                var change = new GitHistory(repo).Changes(repo, tip);
                GitExternalDiff.Open(repo, change.parent, tip, change.paths.Single(), "ugc-test");
                Captured(left, right);
            }
            ShowHead("", body);
            Git("mv -- " + GitProcess.Arg(oldPath) + " " + GitProcess.Arg(newPath));
            File.AppendAllText(Path.Combine(repo, newPath), "five\n");
            Git("commit -qam renamed");
            ShowHead(body, body + "five\n");
            Git("rm -- " + GitProcess.Arg(newPath));
            Git("commit -qm deleted");
            ShowHead(body + "five\n", "");
        }

        [Test]
        public void FileBecomingDirectoryCannotLaunchAdditionalExternalComparisons()
        {
            ConfigureCaptureTool();
            string file = Path.Combine(repo, "entry");
            File.WriteAllText(file, "before");
            Git("add entry");
            Git("commit -qm file");
            File.Delete(file);
            Directory.CreateDirectory(file);
            File.WriteAllText(Path.Combine(file, "child"), "after");
            Git("add -A");
            Git("commit -qm directory");
            string tip = Git("rev-parse HEAD");
            var detail = new GitHistory(repo).Changes(repo, tip);
            var deleted = detail.paths.Single(p => p.Path == "entry");
            var error = Assert.Throws<IOException>(() => GitExternalDiff.Open(repo, detail.parent, tip, deleted, ""));
            Assert.That(error.Message, Does.Contain("additional paths"));
            Assert.That(File.Exists(Path.Combine(repo, ".git/left")), Is.False);
        }

        [Test]
        public void ExternalComparisonExplainsLfsBinaryAndUnconfiguredViewer()
        {
            Git("config diff.tool \"\"");
            File.WriteAllText(Path.Combine(repo, ".gitattributes"), "*.fbx filter=lfs\n*.bin -diff\n");
            File.WriteAllText(Path.Combine(repo, "asset.fbx"), "version https://git-lfs.github.com/spec/v1\n");
            File.WriteAllBytes(Path.Combine(repo, "asset.bin"), new byte[] { 0, 1 });
            File.WriteAllText(Path.Combine(repo, "text.txt"), "text");
            Git("config filter.lfs.required false");
            Git("config filter.lfs.process \"\"");
            Git("config filter.lfs.clean \"\"");
            Git("add .");
            var review = new LocalChanges(repo).Review(LocalAction.Commit, new string[0], CancellationToken.None);
            Assert.That(Assert.Throws<IOException>(() => GitExternalDiff.Open(review, "asset.fbx", "")).Message, Does.Contain("LFS"));
            Assert.That(Assert.Throws<IOException>(() => GitExternalDiff.Open(review, "asset.bin", "")).Message, Does.Contain("binary"));
            Assert.That(Assert.Throws<IOException>(() => GitExternalDiff.Open(review, "text.txt", "")).Message, Does.Contain("diff.tool"));
            Assert.That(Assert.Throws<IOException>(() => GitExternalDiff.Open(review, "text.txt", "ugc-missing-viewer")).Message, Does.Contain("viewer"));
        }

        [UnityTest]
        public IEnumerator VsCodePresetLetsUnityContinueWhileTheViewerIsOpen()
        {
            string file = Path.Combine(repo, "pending.txt");
            File.WriteAllText(file, "original");
            Git("add pending.txt");
            Git("commit -qm original");
            File.WriteAllText(file, "reviewed");
            var review = new LocalChanges(repo).Review(LocalAction.Stage, new[] { "pending.txt" }, CancellationToken.None);
            // Exercise Git for Windows' own vscode adapter with a stand-in for the GUI executable.
            string script = Path.Combine(repo, ".git", "viewer probe");
            File.WriteAllText(script, "#!/bin/sh\nset -eu\n[ \"$#\" = 4 ] && [ \"$1\" = --wait ] && [ \"$2\" = --diff ] || exit 1\n" +
                "cat \"$3\" > .git/left\ncat \"$4\" > .git/right\ntouch .git/viewer-open\n" +
                "for i in 1 2 3 4 5 6 7 8 9 10; do [ -f .git/close-viewer ] && exit 0; sleep 1; done\nexit 1\n",
                new UTF8Encoding(false));
            Git("config difftool.vscode.path " + GitProcess.Arg(script.Replace('\\', '/')));
            Git("config difftool.vscode.cmd \"\"");
            string marker = Path.Combine(repo, ".git/viewer-open");
            var viewer = RepositorySession.OpenExternalDiff(review, "pending.txt", "vscode");
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!viewer.IsCompleted && !File.Exists(marker) && DateTime.UtcNow < deadline) yield return null;
            bool open = File.Exists(marker) && !viewer.IsCompleted;
            bool busy = RepositorySession.Busy;
            Task<string> foreground = null;
            try
            {
                if (open) foreground = RepositorySession.RunLocal(_ => "accepted");
                while (foreground != null && !foreground.IsCompleted && !viewer.IsCompleted) yield return null;
                open &= !viewer.IsCompleted;
            }
            finally { File.WriteAllText(Path.Combine(repo, ".git/close-viewer"), ""); }
            while (!viewer.IsCompleted) yield return null;
            viewer.GetAwaiter().GetResult();
            Assert.That(open && !busy, Is.True, "Viewer must stay open while a new foreground Git action completes.");
            Assert.That(foreground?.GetAwaiter().GetResult(), Is.EqualTo("accepted"));
            Captured("original", "reviewed");
        }

        [UnityTest]
        public IEnumerator LargeAssetCanBeStagedUnstagedAndCommittedWithBoundedPreviews()
        {
            var task = Task.Run(CheckLargeAsset);
            while (!task.IsCompleted) yield return null;
            task.GetAwaiter().GetResult();
        }

        private void CheckLargeAsset()
        {
            const string path = "large.asset";
            string file = Path.Combine(repo, path);
            using (var writer = new StreamWriter(file, false, new UTF8Encoding(false)))
            {
                string line = new string('x', 1023) + "\n";
                for (int i = 0; i < 33 * 1024; i++) writer.Write(line);
            }
            var changes = new LocalChanges(repo);
            LocalReview Review(LocalAction action) => changes.Review(action, new[] { path }, CancellationToken.None);
            void Apply(LocalReview review) => changes.Apply(review, "large reviewed asset", false, CancellationToken.None);
            void CheckPreview(string patch)
            {
                Assert.That(patch.Length, Is.LessThan(GitProcess.PreviewLimit + 100));
                Assert.That(patch, Does.StartWith("Preview truncated"));
            }

            var first = Review(LocalAction.Stage);
            CheckPreview(first.Diff);
            File.AppendAllText(file, "different bytes beyond the visible preview\n");
            Assert.That(Assert.Throws<IOException>(() => Apply(first)).Message, Does.Contain("fresh review"));
            Assert.That(Git("diff --cached --name-only"), Is.Empty);
            var staged = Review(LocalAction.Stage);
            Assert.That(staged.Diff, Is.Not.Empty);
            Apply(staged);
            var unstage = Review(LocalAction.Unstage);
            CheckPreview(unstage.Diff);
            Apply(unstage);
            Assert.That(Git("diff --cached --name-only"), Is.Empty);
            Apply(Review(LocalAction.Stage));
            var commit = Review(LocalAction.Commit);
            CheckPreview(commit.Diff);
            Apply(commit);
            Assert.That(Git("rev-parse HEAD^{tree}"), Is.EqualTo(commit.Before));
            Assert.That(Git("rev-parse HEAD:" + path), Is.EqualTo(Git("hash-object " + path)));
            var history = new GitHistory(repo);
            string tip = Git("rev-parse HEAD");
            var details = history.Changes(repo, tip);
            CheckPreview(history.Diff(repo, details.parent, tip, details.paths.Single()));
            var oversized = Assert.Throws<IOException>(() => GitProcess.Run(repo, "cat-file blob HEAD:" + path, CancellationToken.None));
            Assert.That(oversized.Message, Does.Contain("structured data"));
        }

        [TestCase("head", "Permission denied", false, "access a local file")]
        [TestCase("tail", "Permission denied (publickey)", true, "SSH client")]
        [TestCase("middle", "UGC_REVIEW_CHANGED", false, "fresh review")]
        [TestCase("middle", "unclassified", false, "Git commit failed")]
        public void VerboseHookProducesActionableRedactedErrors(string where, string message, bool network, string expected)
        {
            string hooks = Path.Combine(repo, ".git/fixture hooks");
            Directory.CreateDirectory(hooks);
            string noise = new string('x', 12288);
            // Put the guard marker across a 4 KiB boundary and outside the retained head and tail.
            const string privateText = "private-hook-output";
            string output = where == "head" ? message + noise : where == "tail" ? noise + message :
                noise.Substring(0, noise.Length - 3 - privateText.Length) + message + noise;
            File.WriteAllText(Path.Combine(hooks, "pre-commit"), "#!/bin/sh\nprintf '%s' '" + privateText +
                output + "' >&2\nexit 1\n", new UTF8Encoding(false));
            var error = Assert.Throws<IOException>(() => GitProcess.Run(repo, "commit -qm test --allow-empty",
                CancellationToken.None, gitOptions: "-c " + GitProcess.Arg("core.hooksPath=" + hooks) + " ",
                finishNaturally: true, network: network));
            Assert.That(error.Message, Does.Contain(expected));
            Assert.That(error.Message, Does.Not.Contain("private-hook-output"));
        }

        [UnityTest]
        public IEnumerator BranchPreflightChecksTwoThousandDestinationPathsInBatches()
        {
            var task = Task.Run(CheckLfsBatches);
            while (!task.IsCompleted) yield return null;
            task.GetAwaiter().GetResult();
        }

        private void CheckLfsBatches()
        {
            Git("config filter.lfs.process " + GitProcess.Arg("git-lfs filter-process"));
            string storage = Path.Combine(repo, ".git", "fixture-lfs");
            Git("config lfs.storage " + GitProcess.Arg(storage));
            string[] paths = Enumerable.Range(0, 2000).Select(i => "Assets/[model] β " + i + ".fbx").ToArray();
            var import = new StringBuilder("commit refs/heads/scale\ncommitter Fixture <test@example.invalid> 1000000000 +0000\ndata 5\nscale\n");
            string payload = null, pointer = null;
            using var sha = SHA256.Create();
            for (int i = 0; i < paths.Length; i++)
            {
                string content;
                if (i == 0) content = "β\0binary\n";
                else if (i == 1) content = new string('x', 2048);
                else
                {
                    // Include a repeated blob and put the missing-object check at the far end of the batch.
                    byte[] data = Encoding.ASCII.GetBytes("mesh-" + (i == 3 ? 2 : i));
                    string oid = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                    string dir = Path.Combine(storage, "objects", oid.Substring(0, 2), oid.Substring(2, 2));
                    Directory.CreateDirectory(dir);
                    payload = Path.Combine(dir, oid);
                    File.WriteAllBytes(payload, data);
                    pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:" + oid + "\nsize " + data.Length + "\n";
                    content = pointer;
                }
                import.Append("M 100644 inline ").Append(paths[i]).Append("\ndata ").Append(Encoding.UTF8.GetByteCount(content))
                    .Append('\n').Append(content).Append('\n');
            }
            Git("fast-import --quiet", import.Append("\ndone\n").ToString());
            string tree = Git("rev-parse refs/heads/scale^{tree}");
            var timer = Stopwatch.StartNew();
            BranchCheckout.RequireLocalLfs(repo, tree, paths);
            TestContext.WriteLine("Verified 2,000 paths in " + timer.ElapsedMilliseconds + " ms.");
            File.WriteAllBytes(payload, new byte[1]);
            Assert.That(Assert.Throws<IOException>(() => BranchCheckout.RequireLocalLfs(repo, tree, paths)).Message, Does.Contain(paths[paths.Length - 1]));
            File.Delete(payload);
            Assert.That(Assert.Throws<IOException>(() => BranchCheckout.RequireLocalLfs(repo, tree, paths)).Message, Does.Contain("Missing object"));
            string malformed = Git("hash-object -w --stdin", pointer.Replace("size ", "size -"));
            Git("update-index -z --index-info", "100644 " + malformed + "\t" + paths[2] + "\0");
            Assert.That(Assert.Throws<IOException>(() => BranchCheckout.RequireLocalLfs(repo, Git("write-tree"), new[] { paths[2] })).Message,
                Does.Contain("Invalid Git LFS pointer"));
        }

        [Test]
        public void ComparisonRechecksTrackingRefWithUnchangedLocalStatus()
        {
            Git("remote add origin .");
            string first = Git("rev-parse HEAD");
            Git("update-ref refs/remotes/origin/main " + first);
            var sync = new RemoteSync(repo);
            var old = sync.Inspect("origin", "main");
            string next = Git("commit-tree HEAD^{tree} -p HEAD -m incoming");
            Git("update-ref refs/remotes/origin/main " + next);
            var changed = sync.InspectLocalRefs("origin", "main", old.Local, CancellationToken.None);
            Assert.That(changed.Tip, Is.EqualTo(next));
            Assert.That(changed.Behind, Is.EqualTo(1));
            Git("update-ref refs/heads/main " + next + " " + first);
            var fresh = sync.InspectLocalRefs("origin", "main", null, CancellationToken.None);
            Assert.That(fresh.Local.Head, Is.EqualTo(next));
            Assert.That(fresh.Behind, Is.Zero);
        }

        [UnityTest]
        public IEnumerator ActiveComparisonDoesNotBlockForegroundWork()
        {
            var read = RepositorySession.ReadComparison(null, null);
            Assert.That(RepositorySession.Busy, Is.False);
            var foreground = RepositorySession.RunLocal(_ => "foreground accepted");
            while (!foreground.IsCompleted || !read.IsCompleted) yield return null;
            Assert.That(foreground.GetAwaiter().GetResult(), Is.EqualTo("foreground accepted"));
            Assert.That(read.IsCanceled, Is.True);
        }
    }
}
