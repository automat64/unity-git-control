using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityGitControl.Core;
using UnityGitControl.Editor;
using UnityGitControl.GitCli;
using UnityEngine;

namespace UnityGitControl.Tests
{
    public sealed class CheckoutSafetyTests
    {
        private Scene scene;
        private string file;

        [SetUp]
        public void SetUp()
        {
            // EditMode Test Runner supplies its own untitled bootstrap scene.
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(SceneManager.GetActiveScene().path, Is.Empty);
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            file = Path.GetTempFileName();
            File.WriteAllText(file, "original");
        }

        [TearDown]
        public void TearDown()
        {
            if (scene.IsValid() && scene.isLoaded)
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (file != null) File.Delete(file);
        }

        [Test]
        public void DirtyImportedShaderAllowsUnrelatedPathsButProtectsSourceAndMetadata()
        {
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/CheckoutSafetyFixture.shader");
            try
            {
                File.WriteAllText(path, "Shader \"Hidden/CheckoutSafetyFixture\" { SubShader { Pass {} } }");
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var shader = AssetDatabase.LoadAssetAtPath<UnityEngine.Shader>(path);
                Assert.That(shader, Is.Not.Null);
                EditorUtility.SetDirty(shader);
                const string prefix = "Nested/";
                Assert.DoesNotThrow(() => CheckoutSafety.CheckEditor(prefix, new[] { prefix + "Assets/other.txt" }));
                foreach (var touched in new[] { path, path + ".meta" })
                    Assert.That(() => CheckoutSafety.CheckEditor(prefix, new[] { prefix + touched }),
                        Throws.InvalidOperationException.With.Message.Contains(path));
                Assert.That(EditorUtility.IsDirty(shader), Is.True);
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void DirtyPackageShaderFollowsPackageEditabilityForUnrelatedCheckout()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(CheckoutSafetyTests).Assembly);
            Assert.That(package, Is.Not.Null);
            string path = package.assetPath + "/Tests/Editor/CheckoutFixture.shader";
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            Assert.That(shader, Is.Not.Null);
            var importer = AssetImporter.GetAtPath(path);
            Assert.That(importer, Is.TypeOf<ShaderImporter>());
            Assert.That(EditorUtility.IsDirty(importer), Is.False);
            bool wasDirty = EditorUtility.IsDirty(shader);
            try
            {
                EditorUtility.SetDirty(shader);
                void Check() => CheckoutSafety.CheckEditor("Project/", new[] { "Project/Assets/unrelated.txt" });
                if (package.source == PackageSource.Local || package.source == PackageSource.Embedded)
                    Assert.That(Check, Throws.InvalidOperationException.With.Message.Contains(path + " (Shader)"));
                else
                    Assert.DoesNotThrow(Check);
            }
            finally
            {
                if (!wasDirty) EditorUtility.ClearDirty(shader);
            }
        }

        [Test]
        public void ReportsDirtyMaterialAndSceneTogetherForAnUnrelatedCheckout()
        {
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/CheckoutSafetyFixture.mat");
            try
            {
                var material = new Material(Shader.Find("Sprites/Default"));
                AssetDatabase.CreateAsset(material, path);
                material.renderQueue = 2451;
                EditorUtility.SetDirty(material);
                new GameObject("Unsaved checkout test object");
                EditorSceneManager.MarkSceneDirty(scene);

                var error = Assert.Throws<InvalidOperationException>(() =>
                    CheckoutSafety.CheckEditor("", new[] { "Assets/unrelated.txt" }));
                Assert.That(error.Message, Does.Contain(path + " (Material)").And.Contain("unsaved scene"));
                Assert.That(material.renderQueue, Is.EqualTo(2451));
                Assert.That(scene.isDirty, Is.True);
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [UnityTest]
        public IEnumerator RevertDeletedAssetRestoresOriginalGuidAndRefusesAnAssetMovedInUnity()
        {
            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "Revert-" + Guid.NewGuid().ToString("N")));
            string repo = Path.GetFullPath(folder);
            string gitDir = Path.Combine(Path.GetTempPath(), "ugc-revert-test-" + Guid.NewGuid().ToString("N"));
            const string asset = "Assets/Original.txt";
            string path = folder + "/" + asset;
            string moved = folder + "/Moved.txt";
            string Git(string args) => GitProcess.Run(repo, args, CancellationToken.None, finishNaturally: true);
            try
            {
                AssetDatabase.CreateFolder(folder, "Assets");
                File.WriteAllText(path, "Unity asset");
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                string guid = AssetDatabase.AssetPathToGUID(path);
                byte[] meta = File.ReadAllBytes(path + ".meta");
                Git("init -q -b main --separate-git-dir " + GitProcess.Arg(gitDir));
                Git("config core.autocrlf false");
                Git("config core.hooksPath " + GitProcess.Arg(Path.Combine(gitDir, "no-hooks")));
                Git("add .");
                Git("-c user.name=Fixture -c user.email=test@example.invalid -c commit.gpgSign=false commit -qm base");
                Assert.That(AssetDatabase.MoveAsset(path, moved), Is.Empty);

                var changes = new LocalChanges(repo);
                System.Threading.Tasks.Task<string> Revert()
                {
                    var review = changes.Review(LocalAction.Revert, new[] { asset }, CancellationToken.None);
                    Assert.That(review.Paths, Is.EquivalentTo(new[] { asset, asset + ".meta" }));
                    // This disposable Git root sits inside the host's Assets directory.
                    IReadOnlyDictionary<string, string> guids = null;
                    return RepositorySession.ApplyCheckout("", review.Paths.Select(p => folder + "/" + p).ToArray(),
                        "Test reviewed Revert", beforeWrite => changes.Revert(review, entries =>
                        {
                            guids = entries.ToDictionary(p => folder + "/" + p.Key, p => p.Value);
                            beforeWrite();
                        }), () => CheckoutSafety.CheckRestoredGuids(guids));
                }

                var blocked = Revert();
                while (!blocked.IsCompleted) yield return null;
                Assert.That(blocked.Exception?.GetBaseException().Message, Does.Contain(moved));
                Assert.That(File.Exists(path), Is.False);
                Assert.That(AssetDatabase.AssetPathToGUID(moved), Is.EqualTo(guid));
                Assert.That(AssetDatabase.DeleteAsset(moved), Is.True);
                var restore = Revert();
                while (!restore.IsCompleted) yield return null;
                Assert.That(restore.GetAwaiter().GetResult(), Does.StartWith("Reverted 2"));
                Assert.That(AssetDatabase.LoadAssetAtPath<TextAsset>(path).text, Is.EqualTo("Unity asset"));
                Assert.That(File.ReadAllBytes(path + ".meta"), Is.EqualTo(meta));
                Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.EqualTo(path));
                Assert.That(Git("status --porcelain"), Is.Empty);
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
                if (Directory.Exists(gitDir))
                {
                    foreach (string entry in Directory.EnumerateFiles(gitDir, "*", SearchOption.AllDirectories))
                        File.SetAttributes(entry, FileAttributes.Normal);
                    Directory.Delete(gitDir, true);
                }
            }
        }

        [UnityTest]
        public IEnumerator DirtyImportedFontAtlasSurvivesUnrelatedFastForwardAndRefresh()
        {
            var guid = AssetDatabase.CreateFolder("Assets", "CheckoutFont-" + Guid.NewGuid().ToString("N"));
            string folder = AssetDatabase.GUIDToAssetPath(guid);
            string repo = Path.GetFullPath(folder);
            string scratch = Path.Combine(Path.GetTempPath(), "ugc-font-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            string Git(string args) => GitProcess.Run(repo, args, CancellationToken.None, finishNaturally: true).TrimEnd('\r', '\n');
            try
            {
                string path = folder + "/Fixture.ttf";
                string text = folder + "/incoming.txt";
                File.Copy(Path.Combine(EditorApplication.applicationContentsPath, "Resources/Fonts/RobotoMono-Regular.ttf"), path);
                File.WriteAllText(text, "before");
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                var font = AssetDatabase.LoadAssetAtPath<Font>(path);
                var atlas = (Texture2D)font.material.mainTexture;
                Assert.That(AssetDatabase.GetAssetPath(atlas), Is.EqualTo(path));
                var importer = (TrueTypeFontImporter)AssetImporter.GetAtPath(path);
                string remote = GitProcess.Arg(Path.Combine(scratch, "origin.git"));
                Git("init -q --bare " + remote);
                Git("init -q -b main --separate-git-dir " + GitProcess.Arg(Path.Combine(scratch, "git")));
                Git("config --local user.name Fixture");
                Git("config --local user.email test@example.invalid");
                Git("config --local commit.gpgSign false");
                Git("config --local core.hooksPath " + GitProcess.Arg(Path.Combine(scratch, "no-hooks")));
                Git("add -- .");
                Git("commit -qm base");
                Git("remote add origin " + remote);
                Git("push -qu origin main");
                Git("switch -qc publisher");
                File.WriteAllText(text, "after");
                Git("commit -qam incoming");
                Git("push -q origin HEAD:main");
                Git("switch -q main");
                AssetDatabase.ImportAsset(text, ImportAssetOptions.ForceSynchronousImport);
                Assert.That(AssetDatabase.LoadAssetAtPath<TextAsset>(text).text, Is.EqualTo("before"));
                EditorUtility.SetDirty(atlas);

                const string prefix = "Nested Project/";
                var sync = new RemoteSync(repo);
                var ready = sync.PreparePull(sync.Inspect());
                var plan = sync.PrepareCheckout(ready);
                // This isolated Git worktree is mounted inside the host's Assets folder.
                var paths = plan.paths.Select(p => prefix + folder + "/" + p).ToArray();
                var pull = RepositorySession.ApplyCheckout(prefix, paths, "Test font checkout",
                    beforeWrite => sync.FastForward(ready, plan.lfsPaths, beforeWrite));
                while (!pull.IsCompleted) yield return null;
                Assert.That(pull.GetAwaiter().GetResult(), Does.StartWith("Fast-forwarded"));
                Assert.That(Git("rev-parse HEAD"), Is.EqualTo(ready.Tip));
                Assert.That(Git("status --porcelain"), Is.Empty);
                Assert.That(AssetDatabase.LoadAssetAtPath<TextAsset>(text).text, Is.EqualTo("after"));
                Assert.That(font.material.mainTexture, Is.EqualTo(atlas));
                Assert.That(EditorUtility.IsDirty(atlas), Is.True);

                foreach (string touched in new[] { path, path + ".meta", folder + ".meta" })
                    Assert.That(() => CheckoutSafety.CheckEditor(prefix, new[] { prefix + touched }),
                        Throws.InvalidOperationException.With.Message.Contains(path + " (Texture2D)"));
                importer.fontSize += 1;
                EditorUtility.SetDirty(importer);
                Assert.That(() => CheckoutSafety.CheckEditor(prefix, paths),
                    Throws.InvalidOperationException.With.Message.Contains(path + " (Texture2D)"));
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
                foreach (string entry in Directory.EnumerateFiles(scratch, "*", SearchOption.AllDirectories))
                    File.SetAttributes(entry, FileAttributes.Normal);
                Directory.Delete(scratch, true);
            }
        }
        [UnityTest]
        public IEnumerator SceneDirtiedDuringPreparationRefusesCheckout()
        {
            using var prepared = new ManualResetEventSlim();
            using var proceed = new ManualResetEventSlim();
            bool cleanedUp = false;
            var checkout = RepositorySession.ApplyCheckout("", Array.Empty<string>(), "Checkout safety test", beforeWrite =>
            {
                try
                {
                    prepared.Set();
                    if (!proceed.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                    beforeWrite();
                    File.WriteAllText(file, "incoming");
                    return "success";
                }
                finally { cleanedUp = true; }
            });
            while (!prepared.IsSet && !checkout.IsCompleted) yield return null;
            try { Assert.That(EditorSceneManager.MarkSceneDirty(scene), Is.True); }
            finally { proceed.Set(); }
            while (!checkout.IsCompleted) yield return null;
            Assert.That(checkout.Exception?.GetBaseException().Message, Does.Contain("unsaved scene"));
            Assert.That(cleanedUp, Is.True, "Caller returned before the worker released its preparation locks.");
            Assert.That(scene.isDirty, Is.True);
            Assert.That(File.ReadAllText(file), Is.EqualTo("original"));
        }

        [UnityTest]
        public IEnumerator EditorUpdateCannotDirtySceneDuringDiskWrite()
        {
            using var entered = new ManualResetEventSlim();
            using var edited = new ManualResetEventSlim();
            bool overlapped = false;
            void Edit()
            {
                if (!entered.IsSet || edited.IsSet) return;
                EditorSceneManager.MarkSceneDirty(scene);
                edited.Set();
            }

            EditorApplication.update += Edit;
            try
            {
                var checkout = RepositorySession.ApplyCheckout("", Array.Empty<string>(), "Checkout safety test", beforeWrite =>
                {
                    beforeWrite();
                    entered.Set();
                    // Give an unprotected Editor several frames to deliver the competing edit.
                    overlapped = edited.Wait(TimeSpan.FromMilliseconds(450));
                    File.WriteAllText(file, "incoming");
                    return "success";
                });
                while (!checkout.IsCompleted) yield return null;
                Assert.That(checkout.GetAwaiter().GetResult(), Is.EqualTo("success"));
                var end = DateTime.UtcNow.AddSeconds(5);
                while (!edited.IsSet && DateTime.UtcNow < end) yield return null;
                Assert.That(edited.IsSet && scene.isDirty, Is.True, "The queued edit must still run after checkout.");
                Assert.That(overlapped, Is.False, "An Editor callback edited the scene during disk replacement.");
                Assert.That(File.ReadAllText(file), Is.EqualTo("incoming"));
            }
            finally { EditorApplication.update -= Edit; }
        }
    }
}
