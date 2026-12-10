using System;
using System.Collections;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;
using UnityGitControl.GitCli;

namespace UnityGitControl.Tests
{
    public sealed class GitReadCancellationTests
    {
        [UnityTest]
        public IEnumerator CancellingReadStopsItsChildShell()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ugc-read-tree-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            using var cancel = new CancellationTokenSource();
            try
            {
                // A Git shell alias gives the read process a real shell and sleep descendant.
                File.WriteAllText(Path.Combine(dir, "probe.sh"),
                    "#!/bin/sh\nset -eu\necho ready > started\nsleep 3\necho survived > finished\n", new UTF8Encoding(false));
                var read = Task.Run(() => GitProcess.Run(dir, "-c \"alias.ugcprobe=!sh ./probe.sh\" ugcprobe", cancel.Token));
                var end = DateTime.UtcNow.AddSeconds(10);
                while (!File.Exists(Path.Combine(dir, "started")) && !read.IsCompleted && DateTime.UtcNow < end) yield return null;
                cancel.Cancel();
                while (!read.IsCompleted) yield return null;
                Assert.That(File.Exists(Path.Combine(dir, "started")), Is.True, read.Exception?.GetBaseException().Message);
                Assert.Throws<OperationCanceledException>(() => read.GetAwaiter().GetResult());
                end = DateTime.UtcNow.AddSeconds(3.5);
                while (DateTime.UtcNow < end) yield return null;
                Assert.That(File.Exists(Path.Combine(dir, "finished")), Is.False);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
