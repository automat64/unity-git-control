using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;
using UnityGitControl.Core;
using UnityGitControl.GitCli;

namespace UnityGitControl.Tests
{
    public sealed class GuardedCommitTests
    {
        [UnityTest]
        public IEnumerator SlowHookCannotCommitAnUnreviewedFile()
        {
            var check = Task.Run(ExerciseSlowHook);
            while (!check.IsCompleted) yield return null;
            check.GetAwaiter().GetResult();
        }

        private static void ExerciseSlowHook()
        {
            string repo = Path.Combine(Path.GetTempPath(), "ugc-slow-hook-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(repo);
            try
            {
                string Git(string args)
                {
                    using var p = Process.Start(new ProcessStartInfo("git", args) {
                        WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true
                    });
                    var stdout = p.StandardOutput.ReadToEndAsync();
                    var stderr = p.StandardError.ReadToEndAsync();
                    p.WaitForExit();
                    Assert.That(p.ExitCode, Is.Zero, stderr.Result);
                    return stdout.Result.TrimEnd('\r', '\n');
                }

                Git("init -q -b main");
                Directory.CreateDirectory(Path.Combine(repo, ".git/fixture-hooks"));
                Git("config --local core.hooksPath .git/fixture-hooks");
                Git("config --local user.name Fixture");
                Git("config --local user.email test@example.invalid");
                Git("config --local commit.gpgSign false");
                Git("commit --allow-empty -qm baseline");
                string original = Git("rev-parse HEAD");
                File.WriteAllText(Path.Combine(repo, "reviewed.txt"), "approved");
                Git("add -- reviewed.txt");
                var changes = new LocalChanges(repo);
                var review = changes.Review(LocalAction.Commit, new[] { "reviewed.txt" }, CancellationToken.None);
                Assert.That(review.Paths, Is.EquivalentTo(new[] { "reviewed.txt" }));
                string hook = Path.Combine(repo, ".git/fixture-hooks/pre-commit");
                File.WriteAllText(hook, "#!/bin/sh\nset -eu\necho started > .git/hook-start\nsleep 65\necho unreviewed > hook-extra.txt\ngit add -- hook-extra.txt\necho done > .git/hook-done\n", new UTF8Encoding(false));

                var timer = Stopwatch.StartNew();
                IOException refusal = null;
                try { changes.Apply(review, "reviewed fixture", false, CancellationToken.None); }
                catch (IOException ex) { refusal = ex; }
                bool finishedBeforeReturn = File.Exists(Path.Combine(repo, ".git/hook-done"));
                if (!finishedBeforeReturn && File.Exists(Path.Combine(repo, ".git/hook-start")))
                {
                    // On a regression the abandoned hook may still stage and commit after Apply returns.
                    while (timer.Elapsed.TotalSeconds < 75) Thread.Sleep(100);
                }
                Assert.That(Git("rev-parse HEAD"), Is.EqualTo(original), "The unreviewed hook edit reached the branch.");
                Assert.That(finishedBeforeReturn, Is.True, "Apply returned before the native hook finished.");
                Assert.That(refusal?.Message, Does.Contain("fresh review"));
                Assert.That(Git("diff --cached --name-only"), Is.EqualTo("hook-extra.txt\nreviewed.txt").Or.EqualTo("hook-extra.txt\r\nreviewed.txt"));
                Assert.That(File.Exists(Path.Combine(repo, ".git/index.lock")), Is.False);
                File.WriteAllText(hook, "#!/bin/sh\nset -eu\necho ready > .git/second-hook\n" +
                    "for i in 1 2 3 4 5 6 7 8 9 10; do test -f .git/release-hook && exit 0; sleep 1; done\nexit 1\n", new UTF8Encoding(false));
                var fresh = changes.Review(LocalAction.Commit, new[] { "reviewed.txt", "hook-extra.txt" }, CancellationToken.None);
                using var cancel = new CancellationTokenSource();
                var apply = Task.Run(() => changes.Apply(fresh, "fresh review of both files", false, cancel.Token));
                timer.Restart();
                while (!File.Exists(Path.Combine(repo, ".git/second-hook")) && !apply.IsCompleted && timer.Elapsed.TotalSeconds < 10)
                    Thread.Sleep(50);
                bool hookStarted = File.Exists(Path.Combine(repo, ".git/second-hook"));
                cancel.Cancel();
                File.WriteAllText(Path.Combine(repo, ".git/release-hook"), "");
                Assert.That(apply.GetAwaiter().GetResult(), Does.StartWith("Committed locally:"));
                Assert.That(hookStarted, Is.True, "Cancellation must happen inside the native commit.");
                Assert.That(Git("rev-parse HEAD^{tree}"), Is.EqualTo(fresh.Before));
            }
            finally
            {
                // Git for Windows marks loose objects read-only.
                foreach (string path in Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories))
                    File.SetAttributes(path, FileAttributes.Normal);
                Directory.Delete(repo, true);
            }
        }
    }
}
