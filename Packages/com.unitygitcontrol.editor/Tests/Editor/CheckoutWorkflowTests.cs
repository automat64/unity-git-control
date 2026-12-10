using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;
using UnityGitControl.Editor;
using UnityGitControl.GitCli;

namespace UnityGitControl.Tests
{
    public sealed class CheckoutWorkflowTests
    {
        // Exercise the real Git callbacks without switching branches in the consuming Unity project.
        [UnityTest]
        public IEnumerator FastForwardAndBranchSwitchReplaceTheReviewedFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ugc-checkout-" + Guid.NewGuid().ToString("N"));
            string repo = Path.Combine(dir, "project");
            Directory.CreateDirectory(repo);
            string Git(string args) => GitProcess.Run(repo, args, CancellationToken.None, finishNaturally: true).TrimEnd('\r', '\n');
            try
            {
                string model = Path.Combine(repo, "asset.txt");
                Directory.CreateDirectory(Path.Combine(repo, "ProjectSettings"));
                Directory.CreateDirectory(Path.Combine(repo, "Packages"));
                File.WriteAllText(Path.Combine(repo, "ProjectSettings/ProjectVersion.txt"), "fixture");
                File.WriteAllText(Path.Combine(repo, "Packages/manifest.json"), "{}");
                string remote = GitProcess.Arg(Path.Combine(dir, "bare.git"));
                Git("init -q --bare " + remote);
                Git("init -q -b main");
                Git("config --local user.name Fixture");
                Git("config --local user.email test@example.invalid");
                Git("config --local commit.gpgSign false");
                Git("config --local core.hooksPath .git/no-hooks");
                File.WriteAllText(model, "old");
                Git("add -- .");
                Git("commit -qm base");
                string original = Git("rev-parse HEAD");
                Git("branch original");
                Git("remote add origin " + remote);
                Git("push -qu origin main");
                Git("switch -qc publisher");
                File.WriteAllText(model, "incoming");
                Git("commit -qam incoming");
                string incoming = Git("rev-parse HEAD");
                var sync = new RemoteSync(repo);
                sync.Push(sync.Inspect("origin", "main"));
                Git("switch -q main");

                var ready = sync.PreparePull(sync.Inspect());
                var checkout = sync.PrepareCheckout(ready);
                var pull = RepositorySession.ApplyCheckout("", checkout.paths, "Test fast-forward",
                    beforeWrite => sync.FastForward(ready, checkout.lfsPaths, beforeWrite));
                while (!pull.IsCompleted) yield return null;
                Assert.That(pull.GetAwaiter().GetResult(), Does.StartWith("Fast-forwarded"));
                Assert.That(Git("rev-parse HEAD"), Is.EqualTo(incoming));
                Assert.That(File.ReadAllText(model), Is.EqualTo("incoming"));

                var branches = new GitHistory(repo).Branches();
                var target = branches.Refs.Single(r => r.IsLocal && r.Name == "original");
                var git = new BranchCheckout(repo);
                var plan = git.Prepare(branches, target);
                var switched = RepositorySession.ApplyCheckout("", plan.paths, "Test branch switch",
                    beforeWrite => git.Apply(branches, target, plan.lfsPaths, beforeWrite));
                while (!switched.IsCompleted) yield return null;
                Assert.That(switched.GetAwaiter().GetResult(), Does.StartWith("Switched to original"));
                Assert.That(Git("rev-parse HEAD"), Is.EqualTo(original));
                Assert.That(File.ReadAllText(model), Is.EqualTo("old"));
                Assert.That(Git("status --porcelain"), Is.Empty);
            }
            finally
            {
                foreach (string path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    File.SetAttributes(path, FileAttributes.Normal);
                Directory.Delete(dir, true);
            }
        }
    }
}
