using System;
using System.Collections;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityGitControl.Editor;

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
                Assert.DoesNotThrow(() => CheckoutSafety.CheckEditor());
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
