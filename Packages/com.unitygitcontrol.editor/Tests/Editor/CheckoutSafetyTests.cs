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
        public IEnumerator RevertDeletedMaterialPreservesDirtySceneAndTerrainAndRefusesAnAssetMovedInUnity()
        {
            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "Revert-" + Guid.NewGuid().ToString("N")));
            string repo = Path.GetFullPath(folder);
            string gitDir = Path.Combine(Path.GetTempPath(), "ugc-revert-test-" + Guid.NewGuid().ToString("N"));
            const string asset = "Assets/New Terrain Material.mat";
            string path = folder + "/" + asset;
            string moved = folder + "/Moved.mat";
            string Git(string args) => GitProcess.Run(repo, args, CancellationToken.None, finishNaturally: true);
            try
            {
                AssetDatabase.CreateFolder(folder, "Assets");
                var terrain = new TerrainData();
                AssetDatabase.CreateAsset(terrain, folder + "/Terrain.asset");
                Assert.That(EditorSceneManager.SaveScene(scene, folder + "/TerrainTesting.unity"), Is.True);
                AssetDatabase.CreateAsset(new Material(Shader.Find("Sprites/Default")), path);
                string guid = AssetDatabase.AssetPathToGUID(path);
                byte[] material = File.ReadAllBytes(path);
                byte[] meta = File.ReadAllBytes(path + ".meta");
                Git("init -q -b main --separate-git-dir " + GitProcess.Arg(gitDir));
                Git("config core.autocrlf false");
                Git("config core.hooksPath " + GitProcess.Arg(Path.Combine(gitDir, "no-hooks")));
                Git("add .");
                Git("-c user.name=Fixture -c user.email=test@example.invalid -c commit.gpgSign=false commit -qm base");
                Assert.That(AssetDatabase.MoveAsset(path, moved), Is.Empty);
                var edit = new GameObject("Unsaved terrain scene edit");
                EditorSceneManager.MarkSceneDirty(scene);
                terrain.wavingGrassStrength = 0.37f;
                EditorUtility.SetDirty(terrain);

                var changes = new LocalChanges(repo);
                System.Threading.Tasks.Task<string> Revert()
                {
                    var review = changes.Review(LocalAction.Revert, new[] { asset }, CancellationToken.None);
                    Assert.That(review.Paths, Is.EquivalentTo(new[] { asset, asset + ".meta" }));
                    // This disposable Git root sits inside the host's Assets directory.
                    IReadOnlyDictionary<string, string> guids = null;
                    string[] paths = review.Paths.Select(p => folder + "/" + p).ToArray();
                    return RepositorySession.ApplyCheckout("", paths,
                        "Test reviewed Revert", beforeWrite => changes.Revert(review, entries =>
                        {
                            guids = entries.ToDictionary(p => folder + "/" + p.Key, p => p.Value);
                            beforeWrite();
                        }), () => CheckoutSafety.CheckRestoredGuids(guids), CheckoutSafety.MissingDataAssets("", paths, review.WorkingHashes));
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
                Assert.That(AssetDatabase.LoadAssetAtPath<Material>(path), Is.Not.Null);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(material));
                Assert.That(File.ReadAllBytes(path + ".meta"), Is.EqualTo(meta));
                Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.EqualTo(path));
                Assert.That(scene.isDirty && edit != null && edit.scene == scene, Is.True);
                Assert.That(EditorUtility.IsDirty(terrain), Is.True);
                Assert.That(terrain.wavingGrassStrength, Is.EqualTo(0.37f).Within(0.0001f));
                Assert.That(Git("status --porcelain"), Is.Empty);
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(folder);
                if (Directory.Exists(gitDir))
                {
                    foreach (string entry in Directory.EnumerateFiles(gitDir, "*", SearchOption.AllDirectories))
                        File.SetAttributes(entry, FileAttributes.Normal);
                    Directory.Delete(gitDir, true);
                }
            }
        }

        [Test]
        public void ScopedRevertRequiresOnlyMissingDataFilesFromTheOpenProject()
        {
            const string prefix = "Unity Project/";
            string path = prefix + "Assets/Terrain.mat";
            Assert.That(CheckoutSafety.MissingDataAssets(prefix, new[] { path, path + ".meta" }, new string[2]),
                Is.EqualTo(new[] { "Assets/Terrain.mat" }));
            Assert.That(CheckoutSafety.MissingDataAssets(prefix, new[] { path, path + ".meta" }, new[] { (string)null, "modified" }), Is.Null);
            foreach (string broad in new[] { path + ".meta", prefix + "Assets/Code.cs", prefix + "Packages/manifest.json",
                         "Peer/Assets/Other.mat", prefix + "ProjectSettings/QualitySettings.asset" })
                Assert.That(CheckoutSafety.MissingDataAssets(prefix, new[] { broad }, new string[1]), Is.Null, broad);
        }

        [TestCase("ExtraPackage/Scenes/Open.unity", true)]
        [TestCase("ExtraPackage/Scenes/Open.unity.meta", true)]
        [TestCase("ExtraPackage/Scenes.meta", true)]
        [TestCase("ExtraPackage/Scenes/Other.unity", false)]
        public void LocalPackageFilesUsePhysicalPathsInTheProjectRepository(string incoming, bool touched)
        {
            string root = Path.Combine(Path.GetTempPath(), "fixture");
            string host = Path.Combine(root, "Host");
            string source = Path.Combine(root, "ExtraPackage/Scenes/Open.unity");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { incoming };
            Assert.That(CheckoutSafety.TouchesPackageFile(paths, "Host/", host, source), Is.EqualTo(touched));
            Assert.That(CheckoutSafety.TouchesPackageFile(paths, "", host, source), Is.False);
        }

        [Test]
        public void LockReleaseProtectsOnlyTheDirtySceneOrAssetAndItsMetadata()
        {
            const string prefix = "Game/";
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/LockFixture.mat");
            string scenePath = AssetDatabase.GenerateUniqueAssetPath("Assets/LockFixture.unity");
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);
                Assert.DoesNotThrow(() => CheckoutSafety.CheckLockRelease(prefix, prefix + scenePath));
                var material = new Material(Shader.Find("Sprites/Default"));
                AssetDatabase.CreateAsset(material, path);
                EditorUtility.SetDirty(material);
                EditorSceneManager.MarkSceneDirty(scene);
                foreach (string target in new[] { path, path + ".meta", scenePath, scenePath + ".meta" })
                    Assert.That(() => CheckoutSafety.CheckLockRelease(prefix, prefix + target),
                        Throws.InvalidOperationException.With.Message.Contains(target.Replace(".meta", "")));
                Assert.DoesNotThrow(() => CheckoutSafety.CheckLockRelease(prefix, prefix + "Assets/Other.mat"));
                Assert.That(EditorUtility.IsDirty(material) && scene.isDirty, Is.True);
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(scenePath);
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void LockReleaseProtectsUnsavedImporterSettings()
        {
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/LockImporter.txt");
            try
            {
                File.WriteAllText(path, "fixture");
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = AssetImporter.GetAtPath(path);
                importer.userData = "unsaved";
                EditorUtility.SetDirty(importer);
                Assert.That(() => CheckoutSafety.CheckLockRelease("", path),
                    Throws.InvalidOperationException.With.Message.Contains(path));
                Assert.DoesNotThrow(() => CheckoutSafety.CheckLockRelease("", "Assets/Other.txt"));
                Assert.That(EditorUtility.IsDirty(importer), Is.True);
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void ScopedRevertProtectsAnAffectedLoadedSceneAndDirtyAsset()
        {
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/Touched.mat");
            string scenePath = AssetDatabase.GenerateUniqueAssetPath("Assets/Touched.unity");
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);
                var material = new Material(Shader.Find("Sprites/Default"));
                AssetDatabase.CreateAsset(material, path);
                EditorUtility.SetDirty(material);
                foreach (string target in new[] { path, path + ".meta", scenePath, scenePath + ".meta" })
                    Assert.That(() => CheckoutSafety.CheckEditor("Nested/", new[] { "Nested/" + target }, restoringMissingAssets: true),
                        Throws.InvalidOperationException.With.Message.Contains(target.Replace(".meta", "")));
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(scenePath);
                AssetDatabase.DeleteAsset(path);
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
                Directory.CreateDirectory(Path.Combine(repo, "ProjectSettings"));
                Directory.CreateDirectory(Path.Combine(repo, "Packages"));
                File.WriteAllText(Path.Combine(repo, "ProjectSettings/ProjectVersion.txt"), "fixture");
                File.WriteAllText(Path.Combine(repo, "Packages/manifest.json"), "{}");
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
