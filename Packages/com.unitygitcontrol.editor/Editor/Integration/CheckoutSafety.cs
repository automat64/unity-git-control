using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityGitControl.Editor
{
    internal static class CheckoutSafety
    {
        internal static void CheckEditor(string prefix = "", string[] incoming = null)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("Checkout requires Edit Mode with compilation and asset import finished.");
            if (PrefabStageUtility.GetCurrentPrefabStage() != null)
                throw new InvalidOperationException("Save or discard prefab edits and close Prefab Mode before checkout.");
            var paths = new HashSet<string>(incoming ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isDirty) throw new InvalidOperationException("Save or discard unsaved scene changes before checkout: " + scene.name);
                if (paths.Contains(prefix + scene.path) || paths.Contains(prefix + scene.path + ".meta"))
                    throw new InvalidOperationException("Close the scene that would change on disk, then try again: " + scene.path);
            }
            foreach (var asset in Resources.FindObjectsOfTypeAll<UnityEngine.Object>())
            {
                if (!EditorUtility.IsPersistent(asset) || !EditorUtility.IsDirty(asset)) continue;
                string path = AssetDatabase.GetAssetPath(asset);
                if (path.StartsWith("Assets/", StringComparison.Ordinal) || IsEditablePackageAsset(path)
                    || path.StartsWith("ProjectSettings/", StringComparison.Ordinal))
                    throw new InvalidOperationException("Save or discard unsaved asset changes before checkout: " + path);
            }
        }

        private static bool IsEditablePackageAsset(string path)
        {
            if (!path.StartsWith("Packages/", StringComparison.Ordinal)) return false;
            // Unity can dirty cached shaders during import. Their package sources are read-only.
            var source = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path)?.source;
            return source != PackageSource.BuiltIn && source != PackageSource.Registry
                && source != PackageSource.Git && source != PackageSource.LocalTarball;
        }
    }
}
