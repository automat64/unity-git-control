using System;
using System.Collections;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityGitControl.Editor;

namespace UnityGitControl.Tests
{
    public sealed class PackageUpdatesTests
    {
        private const string Installed = "0.1.0-rc.3", Latest = "0.1.0-rc.4";
        private static readonly DateTime Start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private string key, current, added;
        private int checks;
        private PackageUpdates updates;

        private PackageUpdates Create(Func<CancellationToken, Task<string>> read = null,
            Func<string, CancellationToken, Task> install = null) =>
            new PackageUpdates(key, () => current, (_, token) =>
            {
                checks++;
                return read == null ? Task.FromResult(Latest) : read(token);
            }, install ?? ((version, _) => { added = version; return Task.CompletedTask; }));

        [SetUp]
        public void SetUp()
        {
            key = "UnityGitControl.Test." + Guid.NewGuid().ToString("N");
            current = Installed;
            added = null;
            checks = 0;
            updates = Create();
        }

        [TearDown]
        public void TearDown()
        {
            updates.Dispose();
            EditorPrefs.DeleteKey(key);
            EditorPrefs.DeleteKey(key + "." + Installed);
            EditorPrefs.DeleteKey(key + "." + Latest);
        }

        [Test]
        public void OnlyOfficialDirectGitInstallsCanBeReplaced()
        {
            const string id = GitHubReleases.Name + "@" + GitHubReleases.GitUrl;
            const string tag = id + "#v" + Installed;
            bool Supported(string packageId) => GitHubReleases.SupportsInstall(PackageSource.Git, true, packageId, Installed);
            Assert.That(Supported(id) && Supported(tag), Is.True);
            foreach (string other in new[] { id + "#main", id + "#0123456789ab", id + "#v" + Latest,
                         tag.Replace("automat64", "fork"), tag.Replace("?path=", "?other=") })
                Assert.That(Supported(other), Is.False);
            Assert.That(GitHubReleases.SupportsInstall(PackageSource.Git, false, tag, Installed), Is.False);
            foreach (var source in new[] { PackageSource.Local, PackageSource.Embedded, PackageSource.Registry })
                Assert.That(GitHubReleases.SupportsInstall(source, true, tag, Installed), Is.False);
            current = null;
            updates.Check(false, Start).GetAwaiter().GetResult();
            Assert.That(updates.Notice, Is.Null);
            updates.Check(true, Start).GetAwaiter().GetResult();
            Assert.That(updates.Notice, Is.Not.Empty);
            Assert.That(checks, Is.Zero);
        }

        [Test]
        public void FeedUsesOnlyPublishedProjectTags()
        {
            const string json = "[" +
                "{\"tag_name\":\"v0.1.0-rc.5\",\"draft\":true,\"prerelease\":true}," +
                "{\"tag_name\":\"v0.1.0-rc.4\",\"draft\":false,\"prerelease\":true,\"html_url\":\"https://example.invalid\"}," +
                "{\"tag_name\":\"v0.2.0#other\",\"draft\":false,\"prerelease\":false}]";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            Assert.That(GitHubReleases.Parse(Installed, stream), Is.EqualTo(Latest));
        }

        [Test]
        public void DailyCheckAndReminderSurviveWindowAndAssemblyReload()
        {
            updates.Check(false, Start).GetAwaiter().GetResult();
            Assert.That(updates.Available, Is.EqualTo(Latest));
            updates.Dispose();
            updates = Create();
            updates.Check(false, Start.AddHours(3)).GetAwaiter().GetResult();
            Assert.That(checks, Is.EqualTo(1));
            Assert.That(updates.Available, Is.EqualTo(Latest));
            updates.Dismiss(Start.AddHours(3));
            updates.Dispose();
            updates = Create();
            updates.Check(false, Start.AddHours(26)).GetAwaiter().GetResult();
            Assert.That(checks, Is.EqualTo(1));
            Assert.That(updates.Available, Is.Null);
            updates.Check(false, Start.AddHours(27)).GetAwaiter().GetResult();
            Assert.That(checks, Is.EqualTo(2));
            Assert.That(updates.Available, Is.EqualTo(Latest));
            Assert.That(added, Is.Null);
        }

        [Test]
        public void ManualCheckBypassesPreferenceAndSnoozeButNeverInstalls()
        {
            updates.Automatic = false;
            updates.Check(false, Start).GetAwaiter().GetResult();
            Assert.That(checks, Is.Zero);
            updates.Check(true, Start).GetAwaiter().GetResult();
            updates.Dismiss(Start);
            updates.Check(true, Start).GetAwaiter().GetResult();
            Assert.That(checks, Is.EqualTo(2));
            Assert.That(added, Is.Null);
            var banner = new PackageUpdateBanner(updates);
            Assert.That(banner.Q<Label>("update-summary").text, Does.Contain(Latest));
            Assert.That(banner.Q<Label>("update-status").text, Does.Contain(Installed));
            Assert.That(banner.Q<Button>("dismiss-update").text, Is.EqualTo("Remind me later"));
            updates.Update().GetAwaiter().GetResult();
            Assert.That(added, Is.EqualTo(Latest));
            Assert.That(updates.Available, Is.Null);
        }

        [Test]
        public void UpdateRechecksTheSourceAndVersionBeforeInstalling()
        {
            updates.Check(true, Start).GetAwaiter().GetResult();
            current = null;
            updates.Update().GetAwaiter().GetResult();
            Assert.That(added, Is.Null);
            Assert.That(updates.Available, Is.Null);
            Assert.That(updates.Notice, Does.Contain("changed"));
        }

        [Test]
        public void OfflineAutomaticAttemptsAreSilentAndThrottled()
        {
            updates.Dispose();
            updates = Create(_ => throw new IOException("private diagnostics"));
            updates.Check(false, Start).GetAwaiter().GetResult();
            updates.Check(false, Start.AddMinutes(2)).GetAwaiter().GetResult();
            Assert.That(checks, Is.EqualTo(1));
            Assert.That(updates.Notice, Is.Null);
            updates.Check(true, Start).GetAwaiter().GetResult();
            Assert.That(updates.Notice, Does.Contain("Could not check").And.Not.Contain("private"));
        }

        [Test]
        public void CurrentVersionIsQuietUntilAManualCheck()
        {
            current = Latest;
            updates.Check(false, Start).GetAwaiter().GetResult();
            Assert.That(updates.Available, Is.Null);
            Assert.That(updates.Notice, Is.Null);
            updates.Check(true, Start).GetAwaiter().GetResult();
            Assert.That(updates.Notice, Does.Contain("up to date"));
            Assert.That(added, Is.Null);
        }

        [UnityTest]
        public IEnumerator FailedInstallKeepsTheOfferAndBlocksOverlappingInstalls()
        {
            updates.Dispose();
            var result = new TaskCompletionSource<bool>();
            int calls = 0;
            updates = Create(install: (version, _) => { calls++; return result.Task; });
            updates.Check(true, Start).GetAwaiter().GetResult();
            var first = updates.Update();
            Assert.That(updates.Installing, Is.True);
            updates.Update().GetAwaiter().GetResult();
            updates.Check(true, Start).GetAwaiter().GetResult();
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(checks, Is.EqualTo(1));
            result.SetException(new IOException("private diagnostics"));
            while (!first.IsCompleted) yield return null;
            first.GetAwaiter().GetResult();
            Assert.That(updates.Installing, Is.False);
            Assert.That(updates.Available, Is.EqualTo(Latest));
            Assert.That(updates.Notice, Does.Contain("failed").And.Not.Contain("private"));
        }

        [UnityTest]
        public IEnumerator ReloadDuringCheckCancelsPendingWorkAndIgnoresLateResults()
        {
            updates.Dispose();
            var response = new TaskCompletionSource<string>();
            CancellationToken request = default;
            updates = Create(token => { request = token; return response.Task; });
            var pending = updates.Check(false, Start);
            updates.Check(true, Start).GetAwaiter().GetResult();
            Assert.That(checks, Is.EqualTo(1));
            Assert.That(updates.Checking, Is.True);
            updates.Dispose();
            Assert.That(request.IsCancellationRequested, Is.True);
            response.SetResult(Latest);
            while (!pending.IsCompleted) yield return null;
            pending.GetAwaiter().GetResult();
            Assert.That(updates.Available, Is.Null);
            Assert.That(added, Is.Null);
        }
    }
}
