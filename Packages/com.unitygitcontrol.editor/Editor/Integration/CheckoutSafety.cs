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
        internal static void CheckEnvironment()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("Checkout requires Edit Mode with compilation and asset import finished.");
        }

        internal static void CheckEditor(string prefix, string[] incoming)
        {
            CheckEnvironment();
            var blockers = new SortedSet<string>(StringComparer.Ordinal);
            if (PrefabStageUtility.GetCurrentPrefabStage() != null)
                blockers.Add("Save or discard prefab edits and close Prefab Mode.");
            var paths = new HashSet<string>(incoming, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isDirty) blockers.Add("Save unsaved scene changes in " +
                    (string.IsNullOrEmpty(scene.path) ? "the untitled scene" : scene.path) + ".");
                if (!string.IsNullOrEmpty(scene.path) && TouchesAsset(paths, prefix, scene.path))
                    blockers.Add("Close the scene that would change on disk: " + scene.path);
            }
            foreach (var asset in Resources.FindObjectsOfTypeAll<UnityEngine.Object>())
            {
                if (!EditorUtility.IsPersistent(asset) || !EditorUtility.IsDirty(asset)) continue;
                string path = AssetDatabase.GetAssetPath(asset);
                bool inAssets = path.StartsWith("Assets/", StringComparison.Ordinal);
                if (!inAssets && !IsEditablePackageAsset(path) && !path.StartsWith("ProjectSettings/", StringComparison.Ordinal)) continue;
                if (inAssets && IsGeneratedImportObject(asset, path) && !TouchesAsset(paths, prefix, path)) continue;
                blockers.Add(path + " (" + asset.GetType().Name + ")");
            }
            if (blockers.Count > 0)
                throw new InvalidOperationException("Checkout blocked by Unity. Review these items together:\n" +
                    string.Join("\n", blockers) + "\nSave edits you want to keep and review Pending Changes. " +
                    "If a flag persists after saving, see 'When Unity blocks a checkout' in the package documentation.");
        }

        private static bool TouchesAsset(HashSet<string> paths, string prefix, string path)
        {
            if (paths.Contains(prefix + path)) return true;
            // Replacing a folder's GUID can reimport its children.
            for (;;)
            {
                if (paths.Contains(prefix + path + ".meta")) return true;
                int slash = path.LastIndexOf('/');
                if (slash < 0) return false;
                path = path.Substring(0, slash);
            }
        }

        internal static void CheckRestoredGuids(IReadOnlyDictionary<string, string> assets)
        {
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in assets)
            {
                if (!destinations.Add(pair.Value)) throw new InvalidOperationException("Multiple reviewed assets have the same GUID: " + pair.Value);
                string owner = AssetDatabase.GUIDToAssetPath(pair.Value);
                if (!string.IsNullOrEmpty(owner) && !string.Equals(owner, pair.Key, StringComparison.OrdinalIgnoreCase) &&
                    AssetDatabase.AssetPathToGUID(owner, AssetPathToGUIDOptions.OnlyExistingAssets) == pair.Value)
                    throw new InvalidOperationException("The GUID for " + pair.Key + " is already in use at " + owner +
                        ". Resolve the asset move before reverting.");
            }
        }

        private static bool IsGeneratedImportObject(UnityEngine.Object asset, string path)
        {
            if (asset is Shader && path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) && AssetDatabase.IsMainAsset(asset))
                return AssetImporter.GetAtPath(path) is ShaderImporter shaderImporter && !EditorUtility.IsDirty(shaderImporter);
            if (!(asset is Texture2D) || !AssetDatabase.IsSubAsset(asset)
                || !(AssetImporter.GetAtPath(path) is TrueTypeFontImporter fontImporter) || EditorUtility.IsDirty(fontImporter)) return false;
            // Only the generated atlas qualifies. Font settings, importer edits and standalone textures are editable.
            var font = AssetDatabase.LoadMainAssetAtPath(path) as Font;
            return font != null && font.material != null && font.material.mainTexture == asset;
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
