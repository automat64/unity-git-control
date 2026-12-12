using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityGitControl.Core;
using UnityGitControl.Editor;
using UnityGitControl.GitCli;

namespace UnityGitControl.Tests
{
    public sealed class RepositorySetupTests
    {
        private string fixture, repo;
        private Dictionary<string, string> environment;

        [SetUp]
        public void SetUp()
        {
            fixture = Path.Combine(Path.GetTempPath(), "ugc-setup-" + Guid.NewGuid().ToString("N"));
            repo = Directory.CreateDirectory(Path.Combine(fixture, "project")).FullName;
            environment = new Dictionary<string, string> {
                ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = Path.Combine(fixture, "global.gitconfig"),
                ["GIT_CEILING_DIRECTORIES"] = fixture
            };
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string path in Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories))
                File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(fixture, true);
        }

        private string Git(string args) => GitProcess.Run(repo, args, CancellationToken.None, environment: environment);

        [Test]
        public void MissingWorktreeHasRecoveryAndRecheckDetectsNewRepo()
        {
            var missing = GitSetup.Inspect(Git);
            Assert.That(missing.Select(c => c.Name), Is.EqualTo(new[] { "Git", "Working tree" }));
            Assert.That(missing[1].Status, Is.EqualTo(SetupStatus.Blocked));
            Assert.That(missing[1].Detail, Does.Contain("git init"));
            Assert.That(Directory.Exists(Path.Combine(repo, ".git")), Is.False);
            Git("init -q");
            repo = Directory.CreateDirectory(Path.Combine(repo, "Unity Project")).FullName;
            var ready = GitSetup.Inspect(Git);
            Assert.That(ready.Single(c => c.Name == "Working tree").Status, Is.EqualTo(SetupStatus.Ready));
            Assert.That(ready.Single(c => c.Name == "Remote").Status, Is.EqualTo(SetupStatus.Advisory));
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void IdentityReportsIndividualMissingKeysAndHonorsInheritedConfig(bool name, bool email)
        {
            Git("init -q");
            Git("config user.useConfigOnly true");
            if (name) Git("config --global user.name FixtureAuthor");
            if (email) Git("config --local user.email fixture@example.invalid");
            var identity = GitSetup.CommitIdentity(Git);
            Assert.That(identity.Status, Is.EqualTo(name && email ? SetupStatus.Ready : SetupStatus.Blocked));
            Assert.That(identity.Detail.Contains("Missing user.name"), Is.EqualTo(!name));
            Assert.That(identity.Detail.Contains("Missing user.email"), Is.EqualTo(!email));
            Assert.That(identity.Detail, Does.Not.Contain("FixtureAuthor").And.Not.Contain("fixture@example.invalid"));
        }

        [Test]
        public void ExplicitRoleIdentitiesCanCommitWithoutUserDefaults()
        {
            Git("init -q");
            Git("config user.useConfigOnly true");
            foreach (string role in new[] { "author", "committer" })
            {
                Git("config " + role + ".name Fixture");
                Git("config " + role + ".email fixture@example.invalid");
            }
            Assert.That(GitSetup.CommitIdentity(Git).Status, Is.EqualTo(SetupStatus.Advisory));
            Git("config committer.email \"\"");
            Assert.That(GitSetup.CommitIdentity(Git).Status, Is.EqualTo(SetupStatus.Blocked));
        }

        [Test]
        public void MissingLfsDoesNotHideGitAndRemoteResults()
        {
            Git("init -q");
            Git("remote add origin https://example.invalid/private-test-project");
            var checks = GitSetup.Inspect(args => args == "lfs version" ? throw new IOException("unavailable") : Git(args));
            Assert.That(checks.Single(c => c.Name == "Remote").Status, Is.EqualTo(SetupStatus.Ready));
            Assert.That(checks.Single(c => c.Name == "Git LFS").Status, Is.EqualTo(SetupStatus.Advisory));
            Assert.That(checks.Any(c => c.Detail.Contains("private-test-project")), Is.False);
        }

        [Test]
        public void BrokenGitStopsChecksWithInstallationAdvice()
        {
            var result = GitSetup.Inspect(args => GitProcess.Run(repo, args, CancellationToken.None, Path.Combine(fixture, "missing-git.exe")));
            Assert.That(result.Single().Status, Is.EqualTo(SetupStatus.Blocked));
            Assert.That(result.Single().Detail, Does.Contain("PATH"));
        }

        private CommitDraft ReviewFirstOfTwoStagedFiles()
        {
            Git("init -q -b main");
            Git("config core.hooksPath .git/no-hooks");
            Git("config user.name Fixture");
            Git("config user.email fixture@example.invalid");
            Git("commit --allow-empty -qm baseline");
            File.WriteAllText(Path.Combine(repo, "a.txt"), "a");
            File.WriteAllText(Path.Combine(repo, "b.txt"), "b");
            Git("add a.txt b.txt");
            var draft = new CommitDraft();
            var review = new LocalChanges(repo).Review(LocalAction.CommitSelected, new[] { "a.txt" }, CancellationToken.None);
            draft.SetReview(review, GitSetup.CommitIdentity(Git));
            Assert.That(draft.CanCommit, Is.True);
            return draft;
        }

        [TestCase("external commit")]
        [TestCase("removed file")]
        [TestCase("filter")]
        public void CommitDraftRequiresReselectionWhenTheCheckedRowDisappears(string change)
        {
            var draft = ReviewFirstOfTwoStagedFiles();
            var previous = new HashSet<string>(draft.Review.Selection);
            if (change == "external commit") Git("commit -qm external -- a.txt");
            if (change == "removed file")
            {
                Git("restore --staged -- a.txt");
                File.Delete(Path.Combine(repo, "a.txt"));
            }
            var groups = new GitStatusReader(repo).Read(CancellationToken.None).Groups;
            var visible = groups.Where(g => change != "filter" || g.Path == "b.txt").ToArray();
            Assert.That(visible.Select(g => g.Path), Is.EqualTo(new[] { "b.txt" }));
            Assert.That(draft.RestoreSelection(previous, visible, "Commit a"), Is.Empty);
            Assert.That(draft.Review, Is.Null);
            Assert.That(draft.CanCommit, Is.False);
            draft.RestoreSelection(new HashSet<string>(), groups, "Commit a");
            Assert.That(draft.NeedsSelection, Is.True, "A refresh or clearing the filter is not an explicit selection.");
            draft.SelectionChanged();
            Assert.That(draft.NeedsSelection, Is.False);
            Assert.That(draft.CanCommit, Is.False, "The new selection still needs a review.");
        }

        [Test]
        public void CommitDraftRetainsVisibleRowsAndAllowsAnExplicitClear()
        {
            var draft = new CommitDraft();
            var visible = PorcelainStatus.Parse("# branch.oid abc\0# branch.head main\0? b.txt\0", repo, "", null).Groups;
            var both = new HashSet<string> { "a.txt", "b.txt" };
            Assert.That(draft.RestoreSelection(both, visible, ""), Is.EqualTo(new[] { 0 }));
            Assert.That(draft.NeedsSelection, Is.False);
            Assert.That(draft.RestoreSelection(both, visible, "Commit both"), Is.EqualTo(new[] { 0 }));
            Assert.That(draft.NeedsSelection, Is.True);
            draft.SelectionChanged();
            Assert.That(draft.RestoreSelection(new HashSet<string>(), visible, "Commit all"), Is.Empty);
            Assert.That(draft.NeedsSelection, Is.False);
        }

        [Test]
        public void CommitDraftRechecksIdentityWithoutChangingTheReview()
        {
            var draft = ReviewFirstOfTwoStagedFiles();
            var review = draft.Review;
            Git("config user.email \"\"");
            Git("config committer.email \"\"");
            draft.RecheckIdentity(GitSetup.Inspect(Git));
            Assert.That(draft.CanCommit, Is.False);
            Assert.That(draft.IdentityIssue, Does.Contain("Missing user.email"));
            Git("config user.email fixture@example.invalid");
            Git("config --unset committer.email");
            draft.RecheckIdentity(GitSetup.Inspect(Git));
            Assert.That(draft.CanCommit, Is.True);
            Assert.That(draft.IdentityIssue, Is.Null);
            Assert.That(draft.Review, Is.SameAs(review));
            Assert.That(Git("rev-parse HEAD").Trim(), Is.EqualTo(review.Head));
            Assert.That(Git("write-tree").Trim(), Is.EqualTo(review.Before));
        }

        [Test]
        public void LosingIdentityAfterReviewPreservesIndexAndAllowsRestaging()
        {
            Git("init -q -b main");
            Git("config core.hooksPath .git/no-hooks");
            Git("config user.name Fixture");
            Git("config user.email fixture@example.invalid");
            File.WriteAllText(Path.Combine(repo, "file.txt"), "content");
            Git("add file.txt");
            var changes = new LocalChanges(repo);
            var selected = new[] { "file.txt" };
            var review = changes.Review(LocalAction.Commit, selected, CancellationToken.None);
            Git("config user.email \"\"");
            Git("config committer.email \"\"");
            var refusal = Assert.Throws<IOException>(() => changes.Apply(review, "reviewed", false, CancellationToken.None));
            Assert.That(refusal.Message, Does.Contain("user.email"));
            Assert.That(Git("write-tree").Trim(), Is.EqualTo(review.Before));
            Assert.That(Git("for-each-ref --format=%(objectname) refs/heads/main").Trim(), Is.Empty);
            foreach (var action in new[] { LocalAction.Unstage, LocalAction.Stage })
                changes.Apply(changes.Review(action, selected, CancellationToken.None), "", false, CancellationToken.None);
            Assert.That(Git("write-tree").Trim(), Is.EqualTo(review.Before));
        }
    }
}
