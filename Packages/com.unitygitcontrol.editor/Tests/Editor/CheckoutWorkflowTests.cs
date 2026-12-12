using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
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
        [TestCase("version")]
        [TestCase("manifest")]
        [TestCase("asset")]
        [TestCase("hidden")]
        [TestCase("hook")]
        [TestCase("submodule")]
        public void PullProtectsNestedProjectsAndReportsChangesAfterFastForward(string scenario)
        {
            string dir = Path.Combine(Path.GetTempPath(), "ugc-pull-" + Guid.NewGuid().ToString("N"));
            string source = Path.Combine(dir, "publisher"), repo = Path.Combine(dir, "consumer");
            string project = Path.Combine(source, "Game"), module = Path.Combine(project, "Assets/Scenes");
            string Git(string cwd, string args) => GitProcess.Run(cwd, args, CancellationToken.None, finishNaturally: true).TrimEnd('\r', '\n');
            void Init(string cwd)
            {
                Directory.CreateDirectory(cwd);
                Git(cwd, "init -q -b main");
                Git(cwd, "config user.name Fixture");
                Git(cwd, "config user.email fixture@example.invalid");
                Git(cwd, "config commit.gpgSign false");
                Git(cwd, "config core.hooksPath .git/no-hooks");
            }
            try
            {
                Init(source);
                Directory.CreateDirectory(Path.Combine(project, "Assets"));
                Directory.CreateDirectory(Path.Combine(project, "Packages"));
                Directory.CreateDirectory(Path.Combine(project, "ProjectSettings"));
                File.WriteAllText(Path.Combine(project, "ProjectSettings/ProjectVersion.txt"), "6000.3.10f1");
                File.WriteAllText(Path.Combine(project, "Packages/manifest.json"), "{}");
                File.WriteAllText(Path.Combine(project, "Assets/item.txt"), "before");
                if (scenario == "submodule")
                {
                    Init(module);
                    Git(module, "commit -qm first --allow-empty");
                    File.WriteAllText(Path.Combine(source, ".gitmodules"),
                        "[submodule \"Scenes\"]\n\tpath = Game/Assets/Scenes\n\turl = ./Game/Assets/Scenes\n");
                }
                Git(source, "add .");
                Git(source, "commit -qm base");
                Git(dir, "clone -q --no-hardlinks publisher consumer");
                Git(repo, "config core.hooksPath .git/fixture-hooks");
                string original = Git(repo, "rev-parse HEAD");
                if (scenario == "submodule")
                {
                    Git(repo, "-c protocol.file.allow=always submodule update -q --init");
                    Git(repo, "config submodule.recurse true");
                    Git(module, "commit -qm second --allow-empty");
                }
                if (scenario == "hook")
                {
                    string hooks = Directory.CreateDirectory(Path.Combine(repo, ".git/fixture-hooks")).FullName;
                    File.WriteAllText(Path.Combine(hooks, "post-merge"), "#!/bin/sh\necho changed > after-merge.txt\n", new UTF8Encoding(false));
                }
                if (scenario == "version") File.WriteAllText(Path.Combine(project, "ProjectSettings/ProjectVersion.txt"), "6000.6.9f1");
                if (scenario == "manifest") File.Delete(Path.Combine(project, "Packages/manifest.json"));
                File.WriteAllText(Path.Combine(project, "Assets/item.txt"), "after");
                Git(source, "commit -qam incoming");

                string item = Path.Combine(repo, "Game/Assets/item.txt");
                var sync = new RemoteSync(Path.Combine(repo, "Game"));
                var ready = sync.PreparePull(sync.Inspect());
                Assert.That(ready.Tip, Is.EqualTo(Git(source, "rev-parse HEAD")));
                if (scenario == "manifest" || scenario == "version")
                {
                    Assert.That(() => sync.PrepareCheckout(ready), Throws.TypeOf<IOException>().With.Message.Contains(scenario));
                    Assert.Throws<IOException>(() => sync.FastForward(ready, Array.Empty<string>()));
                    Assert.That(Git(repo, "rev-parse HEAD"), Is.EqualTo(original));
                    Assert.That(Git(repo, "status --porcelain"), Is.Empty);
                    Assert.That(File.ReadAllText(item), Is.EqualTo("before"));
                    return;
                }
                var plan = sync.PrepareCheckout(ready);
                string Apply() => sync.FastForward(ready, plan.lfsPaths);
                if (scenario == "hidden")
                {
                    Git(repo, "update-index --assume-unchanged -- Game/Assets/item.txt");
                    File.WriteAllText(item, "local edit");
                    Assert.That(() => Apply(), Throws.TypeOf<IOException>().With.Message.Contains("assume-unchanged"));
                    Assert.That(Git(repo, "rev-parse HEAD"), Is.EqualTo(original));
                    Assert.That(File.ReadAllText(item), Is.EqualTo("local edit"));
                    return;
                }
                if (scenario == "asset") Assert.That(Apply(), Does.StartWith("Fast-forwarded"));
                else
                {
                    string previous = scenario == "submodule" ? Git(repo, "rev-parse HEAD:Game/Assets/Scenes") : null;
                    var error = Assert.Throws<IOException>(() => Apply());
                    Assert.That(error.Message, Does.StartWith("Fast-forwarded").And.Contain(ready.Tip.Substring(0, 8)));
                    if (scenario == "hook") Assert.That(error.Message, Does.Contain("after-merge.txt"));
                    else
                    {
                        Assert.That(error.Message, Does.Contain("Game/Assets/Scenes (submodule)"));
                        Assert.That(Git(Path.Combine(repo, "Game/Assets/Scenes"), "rev-parse HEAD"), Is.EqualTo(previous));
                    }
                }
                Assert.That(Git(repo, "rev-parse HEAD"), Is.EqualTo(ready.Tip));
                Assert.That(File.ReadAllText(item), Is.EqualTo("after"));
            }
            finally
            {
                foreach (string path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    File.SetAttributes(path, FileAttributes.Normal);
                Directory.Delete(dir, true);
            }
        }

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
