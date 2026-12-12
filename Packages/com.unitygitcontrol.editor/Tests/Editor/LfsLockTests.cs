using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityGitControl.GitCli;

namespace UnityGitControl.Tests
{
    public sealed class LfsLockTests
    {
        private string repo;

        private string Git(string args) =>
            GitProcess.Run(repo, args, CancellationToken.None, finishNaturally: true).TrimEnd('\r', '\n');

        [SetUp]
        public void SetUp()
        {
            repo = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ugc-locks-" + Guid.NewGuid().ToString("N"))).FullName;
            Git("init -q -b main");
            Git("config core.hooksPath .git/fixture-hooks");
            Git("config user.name Fixture");
            Git("config user.email fixture@example.invalid");
            Git("config commit.gpgSign false");
            File.WriteAllText(Path.Combine(repo, "asset.bin"), "tracked");
            Git("add asset.bin");
            Git("commit -qm base");
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string path in Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories))
                File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(repo, true);
        }

        [TestCase("remote")]
        [TestCase("lfs")]
        [TestCase("branch")]
        public void ChangeDuringSecondOwnershipQueryBlocksUnlock(string change)
        {
            using var server = new LockServer();
            Git("remote add team " + server.Url + "/one.git");
            var locks = new LfsLocks(repo);
            var expected = locks.Read("team");
            Assert.That(expected.Find("asset.bin")?.Mine, Is.True);
            server.BeforeSecondResponse = () =>
            {
                if (change == "remote") Git("remote set-url team " + server.Url + "/two.git");
                else if (change == "lfs") Git("config lfs.pushurl " + server.Url + "/two.git/info/lfs");
                else Git("switch -q -c another");
            };
            Assert.That(() => locks.Change(expected, "asset.bin", false),
                Throws.TypeOf<IOException>().With.Message.Contains("Repository or endpoint changed"));
            Assert.That(server.Mutations, Is.Zero);
        }

        [Test]
        public void MultiplePushUrlsCannotSelectAnAmbiguousLockService()
        {
            using var server = new LockServer();
            Git("remote add team " + server.Url + "/read.git");
            Git("remote set-url --push team " + server.Url + "/one.git");
            Git("remote set-url --add --push team " + server.Url + "/two.git");
            Assert.That(() => new LfsLocks(repo).Read("team"),
                Throws.TypeOf<IOException>().With.Message.Contains("single push URL"));
            Assert.That(server.Mutations, Is.Zero);
        }

        [Test]
        public void VerifiedUnlockUsesTheConfiguredLfsPushEndpoint()
        {
            using var server = new LockServer();
            Git("remote add team " + server.Url + "/read.git");
            Git("remote set-url --push team " + server.Url + "/push.git");
            Git("config lfs.pushurl " + server.Url + "/custom");
            var locks = new LfsLocks(repo);
            var after = locks.Change(locks.Read("team"), "asset.bin", false);
            Assert.That(after.Find("asset.bin"), Is.Null);
            Assert.That(server.Mutations, Is.EqualTo(1));
            Assert.That(server.LastMutation, Is.EqualTo("/custom/locks/101/unlock"));
        }

        [TestCase("assume-unchanged")]
        [TestCase("skip-worktree")]
        public void HiddenEditsBlockUnlockEvenWhenStatusIsClean(string flag)
        {
            using var server = new LockServer();
            Git("remote add team " + server.Url + "/one.git");
            var locks = new LfsLocks(repo);
            var expected = locks.Read("team");
            Git("update-index --" + flag + " -- asset.bin");
            string file = Path.Combine(repo, "asset.bin");
            File.WriteAllText(file, "edited locally");
            Assert.That(Git("status --porcelain -- asset.bin"), Is.Empty);
            Assert.That(() => locks.Change(expected, "asset.bin", false),
                Throws.TypeOf<IOException>().With.Message.Contains(flag));
            Assert.That(server.Mutations, Is.Zero);
            Assert.That(File.ReadAllText(file), Is.EqualTo("edited locally"));
            Assert.That(File.GetAttributes(file) & FileAttributes.ReadOnly, Is.EqualTo((FileAttributes)0));
        }

        [Test]
        public void CheckForUnsavedEditsRunsAfterServerVerificationAndCanPreventRelease()
        {
            using var server = new LockServer();
            Git("remote add team " + server.Url + "/one.git");
            bool dirty = false;
            server.BeforeSecondResponse = () => dirty = true;
            string project = Directory.CreateDirectory(Path.Combine(repo, "Game")).FullName;
            var locks = new LfsLocks(project, (prefix, path) =>
            {
                Assert.That(prefix, Is.EqualTo("Game/"));
                Assert.That(path, Is.EqualTo("asset.bin"));
                if (dirty) throw new InvalidOperationException("Unsaved edit");
            });
            var expected = locks.Read("team");
            Assert.That(() => locks.Change(expected, "asset.bin", false),
                Throws.InvalidOperationException.With.Message.Contains("Unsaved edit"));
            Assert.That(server.Mutations, Is.Zero);
        }

        [Test]
        public void EndpointIsRecheckedAfterWaitingForTheEditor()
        {
            using var server = new LockServer();
            Git("remote add team " + server.Url + "/one.git");
            var locks = new LfsLocks(repo, (prefix, path) => Git("config lfs.pushurl " + server.Url + "/two.git/info/lfs"));
            var expected = locks.Read("team");
            Assert.That(() => locks.Change(expected, "asset.bin", false),
                Throws.TypeOf<IOException>().With.Message.Contains("Repository or endpoint changed"));
            Assert.That(server.Mutations, Is.Zero);
        }

        [Test]
        public void RemoteChoicesUseExactUpstreamAndNeverSubstituteForARemovedSelection()
        {
            Git("remote add team ../unused");
            Git("config remote.team.fetch +refs/heads/*:refs/remotes/team-short/*");
            Git("remote add team/alt ../other");
            Git("config branch.main.remote team/alt");
            Git("config branch.main.merge refs/heads/main");
            var locks = new LfsLocks(repo);
            Assert.That(locks.RemoteChoices(null).selected, Is.EqualTo("team/alt"));
            Git("remote add third ../third");
            var refreshed = locks.RemoteChoices("team");
            Assert.That(refreshed.names, Is.EquivalentTo(new[] { "team", "team/alt", "third" }));
            Assert.That(refreshed.selected, Is.EqualTo("team"));
            Git("remote rename team/alt renamed");
            var renamed = locks.RemoteChoices("team/alt");
            Assert.That(renamed.names, Is.EquivalentTo(new[] { "team", "renamed", "third" }));
            Assert.That(renamed.selected, Is.Empty);
            Assert.That(locks.RemoteChoices(renamed.selected).selected, Is.Empty);
        }

        // All URLs point to loopback. Change the local repository after the plain verification
        // request has arrived but before Git LFS can receive its response.
        private sealed class LockServer : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Task worker;
            private volatile bool stopping;
            public readonly string Url;
            public Action BeforeSecondResponse;
            public int Mutations;
            public string LastMutation;

            public LockServer()
            {
                listener.Start();
                Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
                worker = Task.Run(Serve);
            }

            private void Serve()
            {
                int reads = 0;
                while (!stopping)
                {
                    TcpClient client;
                    try { client = listener.AcceptTcpClient(); }
                    catch (SocketException) when (stopping) { return; }
                    catch (ObjectDisposedException) when (stopping) { return; }
                    using (client)
                    {
                        client.ReceiveTimeout = 5000;
                        using var stream = client.GetStream();
                        using var input = new StreamReader(stream, Encoding.ASCII);
                        string path = input.ReadLine().Split(' ')[1];
                        int length = 0;
                        for (string line; !string.IsNullOrEmpty(line = input.ReadLine());)
                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                length = int.Parse(line.Substring("Content-Length:".Length));
                        input.ReadBlock(new char[length], 0, length);
                        const string owner = "{\"id\":\"101\",\"path\":\"asset.bin\",\"owner\":{\"name\":\"Fixture\"}}";
                        string json;
                        if (path.EndsWith("/locks/verify", StringComparison.Ordinal))
                        {
                            if (++reads == 4) BeforeSecondResponse?.Invoke();
                            json = "{\"ours\":[" + (Mutations == 0 ? owner : "") + "],\"theirs\":[]}";
                        }
                        else
                        {
                            Mutations++;
                            LastMutation = path;
                            json = "{\"lock\":" + owner + "}";
                        }
                        byte[] bytes = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\n" +
                            "Content-Type: application/vnd.git-lfs+json\r\nContent-Length: " + json.Length + "\r\n\r\n" + json);
                        stream.Write(bytes, 0, bytes.Length);
                    }
                }
            }

            public void Dispose()
            {
                stopping = true;
                listener.Stop();
                worker.GetAwaiter().GetResult();
            }
        }
    }
}
