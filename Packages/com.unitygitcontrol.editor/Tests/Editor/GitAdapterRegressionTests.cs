using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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

        private string InstallWildcardHook(string name, string query, bool rejectMatches)
        {
            string hooks = Directory.CreateDirectory(Path.Combine(repo, ".git/fixture-hooks")).FullName;
            string script = "#!/bin/sh\nset -eu\n" + query + " -- '*.cs' > .git/hook-paths\n";
            if (rejectMatches) script += "test ! -s .git/hook-paths\n";
            File.WriteAllText(Path.Combine(hooks, name), script, new UTF8Encoding(false));
            return Path.Combine(repo, ".git/hook-paths");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PreCommitHookCanRejectWildcardMatchesInTheReviewedIndex(bool selectedOnly)
        {
            const string chosen = "File[1].cs", sibling = "File1.cs";
            File.WriteAllText(Path.Combine(repo, chosen), "chosen");
            File.WriteAllText(Path.Combine(repo, sibling), "sibling");
            Git("add .");
            string head = Git("rev-parse HEAD");
            string index = Git("write-tree");
            string captured = InstallWildcardHook("pre-commit", "git diff --cached --name-only", rejectMatches: true);
            var changes = new LocalChanges(repo);
            var paths = selectedOnly ? new[] { chosen } : new[] { chosen, sibling };
            var review = changes.Review(LocalAction.CommitSelected, paths, CancellationToken.None);
            Assert.That(LocalChanges.FileDiff(review, chosen, CancellationToken.None), Does.Contain("+chosen").And.Not.Contain("+sibling"));

            Assert.Throws<IOException>(() => changes.Apply(review, "must be rejected", false, CancellationToken.None));
            Assert.That(File.ReadAllLines(captured), Is.EquivalentTo(paths));
            Assert.That(Git("rev-parse HEAD"), Is.EqualTo(head));
            Assert.That(Git("write-tree"), Is.EqualTo(index));
        }

        [Test]
        public void PostIndexHookCanUseWildcardsWhileStagingLiteralPaths()
        {
            const string chosen = "File[1].cs", sibling = "File1.cs";
            File.WriteAllText(Path.Combine(repo, chosen), "chosen");
            File.WriteAllText(Path.Combine(repo, sibling), "sibling");
            string captured = InstallWildcardHook("post-index-change", "git diff --cached --name-only", rejectMatches: false);
            var changes = new LocalChanges(repo);
            var review = changes.Review(LocalAction.Stage, new[] { chosen }, CancellationToken.None);
            changes.Apply(review, "", false, CancellationToken.None);

            Assert.That(Git("diff --cached --name-only"), Is.EqualTo(chosen));
            Assert.That(File.ReadAllLines(captured), Is.EqualTo(new[] { chosen }));
        }

        [Test]
        public void PrePushHookCanRejectWildcardMatchesBeforeUpdatingTheRemote()
        {
            string original = Git("rev-parse HEAD");
            Git("clone -q --bare --no-hardlinks . .git/peer.git");
            Git("remote add origin .git/peer.git");
            File.WriteAllText(Path.Combine(repo, "chosen.cs"), "chosen");
            Git("add chosen.cs");
            Git("commit -qm chosen");
            string captured = InstallWildcardHook("pre-push", "git ls-files", rejectMatches: true);
            var sync = new RemoteSync(repo);
            var target = sync.Inspect("origin", "main");

            Assert.That(RemoteSync.HasOutgoingLfsPointers(target), Is.False);
            Assert.Throws<IOException>(() => sync.Push(target));
            Assert.That(File.ReadAllLines(captured), Is.EqualTo(new[] { "chosen.cs" }));
            Assert.That(Git("--git-dir=.git/peer.git rev-parse refs/heads/main"), Is.EqualTo(original));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PushChecksLfsObjectsFromIntermediateCommitsWithoutAHook(bool missingObject)
        {
            string original = Git("rev-parse HEAD");
            string remote = Path.Combine(repo, ".git/peer.git");
            Git("clone -q --bare --no-hardlinks . " + GitProcess.Arg(remote));
            Git("remote add origin " + GitProcess.Arg(remote));
            Git("fetch -q origin");
            Git("lfs install --local --skip-repo");
            Git("config lfs.storage " + GitProcess.Arg(Path.Combine(repo, ".git/local-lfs")));
            File.WriteAllText(Path.Combine(repo, ".gitattributes"), "*.fbx filter=lfs diff=lfs merge=lfs -text\n");
            byte[] data = { 0, 7, 42, 255 };
            File.WriteAllBytes(Path.Combine(repo, "model.fbx"), data);
            Git("add .");
            Git("commit -qm model");
            string model = Git("rev-parse HEAD");
            Assert.That(Git("show HEAD:model.fbx"), Does.StartWith("version https://git-lfs"));
            Git("rm -q model.fbx .gitattributes");
            Git("commit -qm remove");
            // LFS filters can install hooks during add. Use a fresh, empty hooks path for push.
            Git("config core.hooksPath .git/no-push-hooks");
            var sync = new RemoteSync(repo);
            var target = sync.Inspect("origin", "main");
            Assert.That(RemoteSync.HasOutgoingLfsPointers(target), Is.True);
            Assert.That(RemoteSync.HasOutgoingLfsPointers(sync.Inspect("origin", "new-branch")), Is.True);
            if (missingObject)
            {
                Git("config lfs.storage " + GitProcess.Arg(Path.Combine(repo, ".git/empty-lfs")));
                Git("config lfs.allowincompletepush true");
                Assert.That(Assert.Throws<IOException>(() => sync.Push(target)).Message, Does.Contain("LFS"));
                Assert.That(Git("--git-dir=.git/peer.git rev-parse refs/heads/main"), Is.EqualTo(original));
                return;
            }

            sync.Push(target);
            Git("clone -q --no-hardlinks " + GitProcess.Arg(remote) + " .git/consumer");
            string clone = Path.Combine(repo, ".git/consumer");
            Git("-C .git/consumer config lfs.storage " + GitProcess.Arg(Path.Combine(clone, ".git/independent-lfs")));
            Git("-C .git/consumer lfs install --local --skip-repo");
            Git("-C .git/consumer lfs fetch origin " + model);
            Git("-C .git/consumer switch -q --detach " + model);
            Assert.That(File.ReadAllBytes(Path.Combine(clone, "model.fbx")), Is.EqualTo(data));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool CreateHardLinkW(string newPath, string existingPath, IntPtr security);

        private void ConfigureCaptureTool()
        {
            Git("config diff.tool ugc-test");
            string capture = "cat \"$LOCAL\" > .git/left && cat \"$REMOTE\" > .git/right && " +
                "if test \"$REMOTE\" != /dev/null; then printf viewer-edit > \"$REMOTE\"; fi";
            Git("config difftool.ugc-test.cmd " + GitProcess.Arg(capture));
        }

        [Test]
        public void PublishingAnIndexWaitsForATransientWindowsReader()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) Assert.Ignore("Requires Windows file sharing.");
            string index = Path.Combine(repo, "index-under-test"), candidate = index + ".candidate";
            File.WriteAllText(index, "original");
            File.WriteAllText(candidate, "reviewed");
            Task publish;
            using var started = new ManualResetEventSlim();
            using (File.Open(index, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                publish = Task.Run(() =>
                {
                    started.Set();
                    LocalChanges.PublishIndex(candidate, index, CancellationToken.None);
                });
                Assert.That(started.Wait(TimeSpan.FromSeconds(5)), Is.True);
                Assert.That(publish.Wait(150), Is.False);
                Assert.That(File.ReadAllText(index), Is.EqualTo("original"));
            }
            publish.GetAwaiter().GetResult();
            Assert.That(File.ReadAllText(index), Is.EqualTo("reviewed"));
            Assert.That(File.Exists(candidate), Is.False);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void UnstageRejectsNewlyPartialFilesEvenIfAnotherFileWasAlreadyPartial(bool alreadyPartial)
        {
            string first = Path.Combine(repo, "first");
            string second = Path.Combine(repo, "second");
            File.WriteAllText(first, "one");
            File.WriteAllText(second, "two");
            Git("add .");
            if (alreadyPartial) File.WriteAllText(first, "working one");
            var changes = new LocalChanges(repo);
            var selection = alreadyPartial ? new[] { "first", "second" } : new[] { "second" };
            var review = changes.Review(LocalAction.Unstage, selection, CancellationToken.None);
            Assert.That(review.PartiallyStaged, Is.EqualTo(alreadyPartial));
            File.WriteAllText(second, "working two");
            Assert.That(() => changes.Apply(review, "", false, CancellationToken.None), Throws.TypeOf<IOException>().With.Message.Contains("fresh review"));
            Assert.That(Git("show :second"), Is.EqualTo("two"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("working two"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CommitSelectedUsesIndexedAssetAndMetaAndLeavesOtherEntriesStaged(bool unborn)
        {
            if (unborn) Git("switch --orphan empty");
            string dir = Path.Combine(repo, "Assets");
            Directory.CreateDirectory(dir);
            const string asset = "Assets/Model [1].txt";
            string file = Path.Combine(repo, asset);
            File.WriteAllText(file, "index version");
            File.WriteAllText(file + ".meta", "index metadata");
            File.WriteAllText(Path.Combine(repo, "other.txt"), "keep staged");
            Git("add .");
            string index = Git("write-tree");
            File.WriteAllText(file, "working version");
            var changes = new LocalChanges(repo);
            var review = changes.Review(LocalAction.CommitSelected, new[] { asset }, CancellationToken.None);
            Assert.That(review.Paths, Is.EquivalentTo(new[] { asset, asset + ".meta" }));
            Assert.That(LocalChanges.FileDiff(review, asset, CancellationToken.None), Does.Contain("+index version").And.Not.Contain("index metadata"));
            Assert.That(changes.Apply(review, "selected asset", false, CancellationToken.None), Does.StartWith("Committed locally:"));
            Assert.That(Git("rev-parse HEAD^{tree}"), Is.EqualTo(review.After));
            Assert.That(Git("write-tree"), Is.EqualTo(index));
            Assert.That(Git("diff --cached --name-only"), Is.EqualTo("other.txt"));
            Assert.That(File.ReadAllText(file), Is.EqualTo("working version"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CommitSelectedPreservesStatDataForUnrelatedFilteredFiles(bool splitIndex)
        {
            string filtered = Path.Combine(repo, "mesh.bin");
            string calls = Path.Combine(repo, ".git", "clean-calls");
            Git("config filter.count.clean " + GitProcess.Arg("echo clean >> .git/clean-calls && cat"));
            File.WriteAllText(Path.Combine(repo, ".gitattributes"), "*.bin filter=count\n");
            File.WriteAllText(filtered, "unchanged mesh");
            File.SetLastWriteTimeUtc(filtered, DateTime.UtcNow.AddMinutes(-5));
            Git("add .");
            Git("commit -qm mesh");
            Assert.That(File.Exists(calls), Is.True, "The fixture must exercise the clean filter.");
            foreach (string name in new[] { "chosen", "other" }) File.WriteAllText(Path.Combine(repo, name), name);
            Git("add chosen other");
            if (splitIndex) Git("update-index --split-index");
            File.Delete(calls);
            var changes = new LocalChanges(repo);
            var review = changes.Review(LocalAction.CommitSelected, new[] { "chosen" }, CancellationToken.None);
            changes.Apply(review, "selected", false, CancellationToken.None);
            Assert.That(File.Exists(calls), Is.False, "An unchanged mesh must not pass through its clean filter again.");
            Assert.That(Git("diff --cached --name-only"), Is.EqualTo("other"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CommitStagedGitlinkUsesTheIndexWithoutUpdatingTheSubmodule(bool commitAll)
        {
            Directory.CreateDirectory(Path.Combine(repo, "module"));
            Git("-C module init -q -b main");
            void NestedCommit() => Git("-C module -c user.name=Fixture -c user.email=test@example.invalid -c commit.gpgSign=false commit -qm nested --allow-empty");
            NestedCommit();
            File.WriteAllText(Path.Combine(repo, ".gitmodules"), "[submodule \"module\"]\n\tpath = module\n\turl = ./peer\n");
            Git("add .gitmodules module");
            Git("commit -qm submodule");
            NestedCommit();
            string stagedTip = Git("-C module rev-parse HEAD");
            File.WriteAllText(Path.Combine(repo, "other"), "keep staged");
            Git("add module other");
            NestedCommit();
            string workingTip = Git("-C module rev-parse HEAD");
            var changes = new LocalChanges(repo);
            var keys = commitAll ? new[] { "module", "other" } : new[] { "module" };
            var review = changes.Review(LocalAction.CommitSelected, keys, CancellationToken.None);
            Assert.That(LocalChanges.FileDiff(review, "module", CancellationToken.None), Does.Contain(stagedTip));
            changes.Apply(review, "gitlink", false, CancellationToken.None);
            Assert.That(Git("rev-parse HEAD:module"), Is.EqualTo(stagedTip));
            Assert.That(Git("-C module rev-parse HEAD"), Is.EqualTo(workingTip));
            Assert.That(Git("diff --cached --name-only"), Is.EqualTo(commitAll ? "" : "other"));
        }

        [TestCase(false, LocalAction.CommitSelected)]
        [TestCase(true, LocalAction.CommitSelected)]
        [TestCase(false, LocalAction.Unstage)]
        [TestCase(true, LocalAction.Unstage)]
        public void UnityMoveRequiresBothRowsWhenOnlyOneRenameIsDetected(bool rewriteMeta, LocalAction action)
        {
            const string source = "Game/Assets/Old [1].txt", destination = "Game/Assets/New [1].txt";
            const string metadata = "fileFormatVersion: 2\nguid: 0123456789abcdef0123456789abcdef\nDefaultImporter:\n  userData: ";
            string project = Path.Combine(repo, "Game");
            Directory.CreateDirectory(Path.Combine(project, "Assets"));
            string oldFile = Path.Combine(repo, source), newFile = Path.Combine(repo, destination);
            File.WriteAllText(oldFile, "original asset");
            File.WriteAllText(oldFile + ".meta", metadata + "original");
            Git("add .");
            Git("commit -qm base");
            string head = Git("rev-parse HEAD");
            File.Move(oldFile, newFile);
            File.Move(oldFile + ".meta", newFile + ".meta");
            // A large size change keeps the rewritten member below Git's rename threshold.
            if (rewriteMeta) File.WriteAllText(newFile + ".meta", metadata + new string('c', 512));
            else File.WriteAllText(newFile, new string('d', 512));
            File.WriteAllText(Path.Combine(repo, "other.txt"), "keep staged");
            Git("add -A");
            string index = Git("write-tree");
            File.WriteAllText(newFile, "later edit");

            var state = new GitStatusReader(project).Read(CancellationToken.None);
            var moved = state.Groups.Single(g => g.Path == destination);
            var removed = state.Groups.Single(g => g.Path == source).Members.Single();
            Assert.That(moved.Members.Single(p => p.XY[0] == 'R').OriginalPath, Is.EqualTo(rewriteMeta ? source : source + ".meta"));
            Assert.That(moved.Members.Count(p => p.XY[0] == 'A'), Is.EqualTo(1));
            Assert.That(removed.XY[0], Is.EqualTo('D'));

            var changes = new LocalChanges(project);
            foreach (string half in new[] { destination, source })
            {
                var error = Assert.Throws<IOException>(() => changes.Review(action, new[] { half }, CancellationToken.None));
                Assert.That(error.Message, Does.Contain(destination).And.Contain(removed.Path));
            }
            Assert.That(Git("rev-parse HEAD"), Is.EqualTo(head));
            Assert.That(Git("write-tree"), Is.EqualTo(index));
            var unrelated = changes.Review(action, new[] { "other.txt" }, CancellationToken.None);
            Assert.That(unrelated.Paths, Is.EqualTo(new[] { "other.txt" }));

            var review = changes.Review(action, new[] { source, destination }, CancellationToken.None);
            Assert.That(review.Paths, Is.EquivalentTo(new[] { source, source + ".meta", destination, destination + ".meta" }));
            changes.Apply(review, "move asset", false, CancellationToken.None);
            if (action == LocalAction.CommitSelected)
            {
                Assert.That(Git("diff --name-only -z " + index + " HEAD -- Game/Assets"), Is.Empty);
                Assert.That(Git("write-tree"), Is.EqualTo(index));
            }
            else
            {
                Assert.That(Git("rev-parse HEAD"), Is.EqualTo(head));
                Assert.That(Git("ls-files -z -- Game/Assets"), Is.EqualTo(source + "\0" + source + ".meta\0"));
            }
            Assert.That(Git("diff --cached --name-only"), Is.EqualTo("other.txt"));
            Assert.That(File.ReadAllText(newFile), Is.EqualTo("later edit"));
        }

        [Test]
        public void CommitSelectedIncludesStagedRenameAndDeletion()
        {
            foreach (string name in new[] { "old", "removed", "another" }) File.WriteAllText(Path.Combine(repo, name), name);
            Git("add .");
            Git("commit -qm base");
            Git("mv old renamed");
            Git("rm removed");
            File.WriteAllText(Path.Combine(repo, "another"), "pending");
            Git("add another");
            var changes = new LocalChanges(repo);
            var review = changes.Review(LocalAction.CommitSelected, new[] { "renamed", "removed" }, CancellationToken.None);
            Assert.That(review.Paths, Is.EquivalentTo(new[] { "renamed", "old", "removed" }));
            changes.Apply(review, "move and delete", false, CancellationToken.None);
            Assert.That(Git("diff --cached --name-only"), Is.EqualTo("another"));
            Assert.That(Git("show HEAD:renamed"), Is.EqualTo("old"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CommitSelectedRejectsNewIndexContentBeforeAndDuringCommit(bool duringHook)
        {
            foreach (string name in new[] { "chosen", "other" }) File.WriteAllText(Path.Combine(repo, name), name);
            Git("add .");
            var changes = new LocalChanges(repo);
            string head = Git("rev-parse HEAD");
            string[] keys = { "chosen" };
            var review = changes.Review(LocalAction.CommitSelected, keys, CancellationToken.None);
            File.WriteAllText(Path.Combine(repo, "new"), "external stage");
            if (duringHook)
            {
                string hooks = Path.Combine(repo, ".git/fixture-hooks");
                Directory.CreateDirectory(hooks);
                File.WriteAllText(Path.Combine(hooks, "pre-commit"), "#!/bin/sh\nunset GIT_INDEX_FILE\ngit add new\n", new UTF8Encoding(false));
            }
            else Git("add new");
            Assert.That(() => changes.Apply(review, "stale", false, CancellationToken.None), Throws.TypeOf<IOException>().With.Message.Contains("fresh review"));
            Assert.That(Git("rev-parse HEAD"), Is.EqualTo(head));
            Assert.That(Git("show :new"), Is.EqualTo("external stage"));
        }

        [TestCase("delete")]
        [TestCase("readonly")]
        [TestCase("edited")]
        [TestCase("staged")]
        [TestCase("missing")]
        [TestCase("locked")]
        public void PermanentDeletionChecksBothUntrackedMembersAtWriteTime(string scenario)
        {
            Directory.CreateDirectory(Path.Combine(repo, "Assets"));
            const string asset = "Assets/New [1].cs";
            string file = Path.Combine(repo, asset);
            File.WriteAllText(file, "script");
            File.WriteAllText(file + ".meta", "guid: original");
            var changes = new LocalChanges(repo);
            var review = changes.Review(LocalAction.Delete, new[] { asset }, CancellationToken.None);
            Assert.That(review.Paths, Is.EquivalentTo(new[] { asset, asset + ".meta" }));
            Assert.That(File.Exists(file), Is.True, "Opening or cancelling the confirmation must preserve both files.");
            string hardLink = Path.Combine(repo, ".git", "retained-script-link");
            if (scenario == "readonly")
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    Assert.That(CreateHardLinkW(hardLink, file, IntPtr.Zero), Is.True);
                foreach (string path in new[] { file, file + ".meta" })
                    File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            }
            if (scenario == "delete" || scenario == "readonly")
            {
                changes.Delete(review, () => { });
                Assert.That(File.Exists(file) || File.Exists(file + ".meta"), Is.False);
                Assert.That(Directory.GetDirectories(Path.Combine(repo, ".git"), "*.ugc-delete-*"), Is.Empty);
                if (scenario == "readonly" && Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    Assert.That(File.ReadAllText(hardLink), Is.EqualTo("script"));
                    Assert.That(File.GetAttributes(hardLink).HasFlag(FileAttributes.ReadOnly), Is.True);
                }
                Assert.That(Git("status --porcelain"), Is.Empty);
                return;
            }
            if (scenario == "staged") Git("add Assets");
            if (scenario == "missing") File.Delete(file + ".meta");
            using (scenario == "locked" ? File.Open(file + ".meta", FileMode.Open, FileAccess.Read, FileShare.Read) : null)
                Assert.Throws<IOException>(() => changes.Delete(review, () => { if (scenario == "edited") File.WriteAllText(file, "later edit"); }));
            Assert.That(File.ReadAllText(file), Is.EqualTo(scenario == "edited" ? "later edit" : "script"));
            if (scenario != "missing") Assert.That(File.ReadAllText(file + ".meta"), Is.EqualTo("guid: original"));
            if (scenario == "staged") Assert.That(Git("ls-files -z").Split('\0').Length, Is.EqualTo(3));
            Assert.That(File.Exists(Path.Combine(repo, ".git/index.lock")), Is.False);
        }

        [Test]
        public void DeleteRefusesUntrackedFileWithCleanTrackedMetadataAndFolderMetadata()
        {
            Directory.CreateDirectory(Path.Combine(repo, "Assets/Folder"));
            File.WriteAllText(Path.Combine(repo, "Assets/Folder.meta"), "folder guid");
            File.WriteAllText(Path.Combine(repo, "Assets/New.cs.meta"), "tracked guid");
            Git("add Assets/New.cs.meta");
            Git("commit -qm metadata");
            File.WriteAllText(Path.Combine(repo, "Assets/New.cs"), "new file");
            var changes = new LocalChanges(repo);
            foreach (string name in new[] { "Folder", "New.cs" })
                Assert.Throws<IOException>(() => changes.Review(LocalAction.Delete, new[] { "Assets/" + name }, CancellationToken.None));
        }

        private void PrepareLfsScratch(string afterClean = null)
        {
            Git("lfs install --local --skip-repo");
            Git("config lfs.storage " + GitProcess.Arg(Path.Combine(repo, ".git", "lfs-data")));
            string filter = afterClean == null ? "lfs" : "fixture";
            if (afterClean != null)
            {
                // Run the real LFS clean step, then control how the filter exits.
                Git("config filter.fixture.required true");
                Git("config filter.fixture.clean " + GitProcess.Arg("git lfs clean -- %f && echo ready > .git/clean-ready && " + afterClean));
            }
            File.WriteAllText(Path.Combine(repo, ".gitattributes"), "*.bin filter=" + filter + " -text\n");
            Git("add .gitattributes");
            Git("commit -qm filters");
            Directory.CreateDirectory(Path.Combine(repo, ".git/fixture-hooks"));
            File.WriteAllText(Path.Combine(repo, ".git/fixture-hooks/pre-push"), "#!/bin/sh\nexit 1\n");
            File.WriteAllText(Path.Combine(repo, "model.bin"), "staged model");
        }

        private void AssertNoLfsScratch()
        {
            Assert.That(Directory.GetFileSystemEntries(Path.Combine(repo, ".git"), "index.ugc-*"), Is.Empty);
            Assert.That(File.ReadAllText(Path.Combine(repo, ".git/fixture-hooks/pre-push")), Is.EqualTo("#!/bin/sh\nexit 1\n"));
        }

        [Test]
        public void LfsScratchHooksAreIsolatedForStageAndRevert()
        {
            PrepareLfsScratch();
            var changes = new LocalChanges(repo);
            var selection = new[] { "model.bin" };
            var stage = changes.Review(LocalAction.Stage, selection, CancellationToken.None);
            AssertNoLfsScratch();
            changes.Apply(stage, "", false, CancellationToken.None);
            AssertNoLfsScratch();
            Assert.That(Git("show :model.bin"), Does.StartWith("version https://git-lfs"));
            File.WriteAllText(Path.Combine(repo, "model.bin"), "edited after staging");
            var revert = changes.Review(LocalAction.Revert, selection, CancellationToken.None);
            AssertNoLfsScratch();
            changes.Revert(revert, _ => { });
            AssertNoLfsScratch();
            Assert.That(File.ReadAllText(Path.Combine(repo, "model.bin")), Is.EqualTo("staged model"));
        }

        [Test]
        public void LfsScratchIsReleasedAfterFilterFailure()
        {
            PrepareLfsScratch("exit 1");
            string tree = Git("write-tree");
            Assert.Throws<IOException>(() => new LocalChanges(repo).Review(LocalAction.Stage, new[] { "model.bin" }, CancellationToken.None));
            Assert.That(File.Exists(Path.Combine(repo, ".git/clean-ready")), Is.True);
            Assert.That(Git("write-tree"), Is.EqualTo(tree));
            AssertNoLfsScratch();
        }

        [UnityTest]
        public IEnumerator LfsScratchIsReleasedAfterCancelledFilterFinishes()
        {
            PrepareLfsScratch("i=0; while test ! -f .git/finish-clean && test $i -lt 100; do i=$((i+1)); sleep 0.1; done; " +
                "test -f .git/finish-clean && echo done > .git/clean-done");
            string tree = Git("write-tree");
            using var cancel = new CancellationTokenSource();
            var task = Task.Run(() => new LocalChanges(repo).Review(LocalAction.Stage, new[] { "model.bin" }, cancel.Token));
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!File.Exists(Path.Combine(repo, ".git/clean-ready")) && !task.IsCompleted && DateTime.UtcNow < deadline)
                yield return null;
            cancel.Cancel();
            File.WriteAllText(Path.Combine(repo, ".git/finish-clean"), "finish");
            while (!task.IsCompleted) yield return null;
            Assert.Throws<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            Assert.That(File.Exists(Path.Combine(repo, ".git/clean-done")), Is.True);
            Assert.That(Git("write-tree"), Is.EqualTo(tree));
            AssertNoLfsScratch();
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

        [Test]
        public void RevertRejectsSameLengthLfsCorruptionBeforeReplacingTheAssetOrItsMetadata()
        {
            const string asset = "Assets/Model.fbx";
            string file = Path.Combine(repo, asset);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string storage = Path.Combine(repo, ".git", "isolated-lfs");
            Git("config lfs.storage " + GitProcess.Arg(storage));
            Git("lfs install --local --skip-repo");
            File.WriteAllText(Path.Combine(repo, ".gitattributes"), "*.fbx filter=lfs diff=lfs merge=lfs -text\n");
            File.WriteAllText(file, "file");
            File.WriteAllText(file + ".meta", "original metadata");
            Git("add .");
            Git("commit -qm model");
            string tree = Git("write-tree");
            string oid = Git("show :" + asset).Split('\n').Single(line => line.StartsWith("oid sha256:", StringComparison.Ordinal)).Substring(11);
            string payload = Path.Combine(storage, "objects", oid.Substring(0, 2), oid.Substring(2, 2), oid);
            File.WriteAllText(file, "working asset");
            File.WriteAllText(file + ".meta", "working metadata");
            var changes = new LocalChanges(repo);
            var review = changes.Review(LocalAction.Revert, new[] { asset }, CancellationToken.None);
            Assert.That(review.Paths, Is.EquivalentTo(new[] { asset, asset + ".meta" }));
            Assert.That(File.ReadAllText(payload), Is.EqualTo("file"));
            File.WriteAllText(payload, "junk");

            var error = Assert.Throws<IOException>(() => changes.Revert(review, _ => Assert.Fail("Reached the write gate.")));
            Assert.That(error.Message, Does.Contain("SHA-256").And.Contain(asset));
            Assert.That(File.ReadAllBytes(file), Is.EqualTo(Encoding.UTF8.GetBytes("working asset")));
            Assert.That(File.ReadAllBytes(file + ".meta"), Is.EqualTo(Encoding.UTF8.GetBytes("working metadata")));
            Assert.That(Git("write-tree"), Is.EqualTo(tree));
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
            var expected = BranchCheckout.RequireLocalLfs(repo, tree, paths);
            Assert.That(expected.Count, Is.EqualTo(paths.Length - 2));
            Assert.That(expected[paths[2]], Is.EqualTo(expected[paths[3]]));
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
