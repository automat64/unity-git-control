using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityGitControl.GitCli;

namespace UnityGitControl.Tests
{
    public sealed class GitParserTests
    {
        private const string Headers = "# branch.oid abc\0# branch.head main\0# branch.upstream origin/main\0";

        [Test]
        public void PorcelainPreservesRenameConflictAndAssetMetadata()
        {
            const string path = "Project/Assets/Model [β].fbx";
            var state = PorcelainStatus.Parse(Headers + "2 RM N... 100644 100644 100644 abc def R100 " + path +
                "\0old\tname\0? " + path + ".meta\0u UU N... 100644 100644 100644 100644 a b c unresolved\0",
                "root", "Project/", "Merge");
            Assert.That(state.Upstream, Is.EqualTo("origin/main"));
            Assert.That(state.Groups.Count, Is.EqualTo(2));
            var group = state.Groups.Single(g => g.Path == path);
            Assert.That(group.Members[0].OriginalPath, Is.EqualTo("old\tname"));
            Assert.That(group.Members[0].Staged && group.Members[0].Unstaged && group.Members[1].Untracked, Is.True);
            Assert.That(state.Groups.Single(g => g.Path == "unresolved").Members[0].Conflict, Is.True);
        }

        [TestCase("Project/Packages/com.example/Old.txt", "R.", "D.", true)]
        [TestCase("Project/Packages/com.example/Old.txt", "C.", "D.", false)]
        [TestCase("Project/Packages/com.example/Old.txt", "R.", ".D", false)]
        [TestCase("Project/Docs/Old.txt", "R.", "D.", false)]
        [TestCase("Other/Assets/Old.txt", "R.", "D.", false)]
        public void UnityMoveCheckUsesStagedRemovalsInTheCurrentProject(string source, string status, string companion, bool split)
        {
            const string destination = "Project/Assets/New.txt";
            var state = PorcelainStatus.Parse(Headers +
                "2 " + status + " N... 100644 100644 100644 abc abc " + status[0] + "100 " + destination + "\0" + source + "\0" +
                "1 " + companion + " N... 100644 100644 000000 def def " + source + ".meta\0", "root", "Project/", null);
            Assert.That(state.FindSplitStagedMove(new HashSet<string> { destination }).HasValue, Is.EqualTo(split));
        }

        [TestCase("Project/Assets/New.txt.meta", false)]
        [TestCase("Project/Assets/Other.txt.meta", true)]
        public void UnityMoveWithTwoRenamesOnlyNeedsBothRowsWhenDestinationsDiffer(string meta, bool split)
        {
            const string destination = "Project/Assets/New.txt";
            var state = PorcelainStatus.Parse(Headers +
                "2 R. N... 100644 100644 100644 abc abc R100 " + destination + "\0Project/Assets/Old.txt\0" +
                "2 R. N... 100644 100644 100644 def def R100 " + meta + "\0Project/Assets/Old.txt.meta\0",
                "root", "Project/", null);
            Assert.That(state.FindSplitStagedMove(new HashSet<string> { destination }).HasValue, Is.EqualTo(split));
        }

        [TestCase("? unterminated")]
        [TestCase("2 R. N... 1 1 1 a b R100 destination\0")]
        [TestCase("u UU incomplete\0")]
        public void IncompleteStatusIsRejected(string record) =>
            Assert.Throws<InvalidDataException>(() => PorcelainStatus.Parse(Headers + record, "root", "", null));

        [TestCase("")]
        [TestCase("with spaces\tand tabs")]
        [TestCase("C:\\nested path\\")]
        [TestCase("a\\\\\"b\"c\\")]
        public void WindowsArgumentsRoundTripThroughGit(string value)
        {
            string args = "config --file NUL -z " + GitProcess.Arg("--default=" + value) + " --get ugctest.missing";
            Assert.That(GitProcess.Run(Path.GetTempPath(), args, CancellationToken.None), Is.EqualTo(value + "\0"));
        }

        [Test]
        public void LockPatternsEscapeLiteralGlobsAndFoldExtensionCase()
        {
            Assert.That(LockRules.Pattern("Assets/a [1]*?.FBX", false),
                Is.EqualTo("\"/Assets/a \\\\[1\\\\]\\\\*\\\\?.FBX\" lockable"));
            Assert.That(LockRules.Pattern("Assets/a.fBx", true), Is.EqualTo("\"*.[fF][bB][xX]\" lockable"));
            Assert.Throws<IOException>(() => LockRules.Pattern("LICENSE", true));
        }

        private const string Locks = "{\"ours\":[{\"id\":\"1\",\"path\":\"Textures/a b\",\"owner\":{\"name\":\"Me\"}}]," +
            "\"theirs\":[{\"id\":\"2\",\"path\":\"Other\",\"owner\":{\"name\":\"Peer\"}}]}";
        private const string Plain = "  Other   \tPeer  \tID:2\nO Textures/a b \tMe \tID:1\n";

        [Test]
        public void LockOwnershipIsReconciledByIdAcrossBothResponses()
        {
            var locks = LfsLocks.ParseVerifiedLocks(Locks, Plain);
            Assert.That(locks.Single(l => l.Mine).Path, Is.EqualTo("Textures/a b"));
            Assert.That(locks.Single(l => !l.Mine).Owner, Is.EqualTo("Peer"));
            Assert.That(LfsLocks.ParseVerifiedLocks("{\"ours\":[],\"theirs\":[]}", ""), Is.Empty);
        }

        [TestCase("Peer", "Stranger")]
        [TestCase("ID:2", "ID:1")]
        [TestCase("O Textures", "  Textures")]
        [TestCase(Plain, "")]
        public void InconsistentLockResponsesFailClosed(string original, string changed) =>
            Assert.Throws<IOException>(() => LfsLocks.ParseVerifiedLocks(Locks, Plain.Replace(original, changed)));

        [Test]
        public void HistoryPreservesBothPathsForCopiesAndRenames()
        {
            var rows = GitHistory.ParseChanges("R100\0old\tname\0new\nname\0C075\0source\0copy\0D\0removed\0");
            Assert.That(rows.Select(r => r.Path), Is.EqualTo(new[] { "new\nname", "copy", "removed" }));
            Assert.That(rows.Select(r => r.Previous), Is.EqualTo(new[] { "old\tname", "source", null }));
            Assert.That(rows.Select(r => r.Status), Is.EqualTo(new[] { "R100", "C075", "D" }));
        }

        [TestCase("R100\0old\0")]
        [TestCase("D\0truncated")]
        [TestCase("A\0\0")]
        public void IncompleteHistoryFailsClosed(string records) =>
            Assert.Throws<InvalidDataException>(() => GitHistory.ParseChanges(records));

        [Test]
        public void IncompatibleExecutableIsDiagnosedBeforeReadingRepositoryState()
        {
            // LFS accepts a plain --version but is not the Git executable expected by the status reader.
            var reader = new GitStatusReader(Path.GetTempPath(), "git-lfs");
            var error = Assert.Throws<IOException>(() => reader.Read(CancellationToken.None));
            Assert.That(error.Message, Does.Contain("Git for Windows 2.48 or newer"));
        }

        [Test]
        public void VersionProbeRetriesFailureAndCachesSuccess()
        {
            string executable = "fixture-" + Guid.NewGuid().ToString("N");
            Assert.Throws<IOException>(() => GitProcess.EnsureSupported(executable, () => "git version 2.40.0"));
            int probes = 0;
            string Probe() { probes++; return "git version 2.48.1.windows.1"; }
            GitProcess.EnsureSupported(executable, Probe);
            GitProcess.EnsureSupported(executable, Probe);
            Assert.That(probes, Is.EqualTo(1));
        }

        [TestCase("git version 2.48.0.windows.1", true)]
        [TestCase("git version 3.0.0", true)]
        [TestCase("git version 2.47.9.windows.1", false)]
        [TestCase("git version 2", false)]
        [TestCase("unexpected", false)]
        public void MinimumVersionIsCheckedBeforeFeatureUse(string version, bool supported)
        {
            if (supported) GitProcess.RequireSupportedVersion(version);
            else Assert.That(Assert.Throws<IOException>(() => GitProcess.RequireSupportedVersion(version)).Message, Does.Contain("2.48"));
        }
    }
}
