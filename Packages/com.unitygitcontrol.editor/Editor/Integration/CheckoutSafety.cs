using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityGitControl.Editor
{
    internal static class CheckoutSafety
    {
        // These data files can be imported individually. Code, plugins, settings and unknown
        // formats retain the project-wide checkout checks because importing them can reload the Editor.
        private static readonly HashSet<string> dataExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mat", ".asset", ".unity", ".prefab", ".anim", ".controller", ".overrideController", ".playable",
            ".fbx", ".obj", ".glb", ".gltf", ".png", ".jpg", ".jpeg", ".tga", ".tif", ".tiff", ".psd",
            ".exr", ".hdr", ".wav", ".mp3", ".ogg", ".aiff", ".ttf", ".otf", ".txt"
        };

        internal static string[] MissingDataAssets(string prefix, IReadOnlyList<string> paths, IReadOnlyList<string> workingHashes)
        {
            if (paths.Count == 0 || workingHashes.Count != paths.Count) return null;
            var sources = new HashSet<string>(StringComparer.Ordinal);
            var owners = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < paths.Count; i++)
            {
                if (workingHashes[i] != null || !paths[i].StartsWith(prefix + "Assets/", StringComparison.Ordinal)) return null;
                string path = paths[i].Substring(prefix.Length);
                bool meta = path.EndsWith(".meta", StringComparison.Ordinal);
                string owner = meta ? path.Substring(0, path.Length - 5) : path;
                if (!dataExtensions.Contains(Path.GetExtension(owner))) return null;
                owners.Add(owner);
                if (!meta) sources.Add(owner);
            }
            // Metadata alone could replace the GUID of a live asset or folder.
            if (!sources.SetEquals(owners)) return null;
            var assets = new string[sources.Count];
            sources.CopyTo(assets);
            return assets;
        }

        internal static void CheckEnvironment()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("This operation requires Edit Mode with compilation and asset import finished.");
        }

        internal static void CheckLockRelease(string prefix, string path)
        {
            CheckEnvironment();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { path };
            void Check(string edited)
            {
                if (!string.IsNullOrEmpty(edited) && TouchesAsset(paths, prefix, edited))
                    throw new InvalidOperationException("Save or discard unsaved Unity edits to " + edited + " before releasing its lock.");
            }

            var prefab = PrefabStageUtility.GetCurrentPrefabStage();
            if (prefab != null && prefab.scene.isDirty) Check(prefab.assetPath);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isDirty) Check(scene.path);
            }
            foreach (var asset in Resources.FindObjectsOfTypeAll<UnityEngine.Object>())
            {
                if (asset is AssetImporter importer)
                {
                    if (EditorUtility.IsDirty(importer)) Check(importer.assetPath);
                }
                else if (EditorUtility.IsPersistent(asset) && EditorUtility.IsDirty(asset))
                    Check(AssetDatabase.GetAssetPath(asset));
            }
        }

        internal static void CheckEditor(string prefix, string[] incoming, bool restoringMissingAssets = false)
        {
            CheckEnvironment();
            var blockers = new SortedSet<string>(StringComparer.Ordinal);
            if (PrefabStageUtility.GetCurrentPrefabStage() != null)
                blockers.Add("Save or discard prefab edits and close Prefab Mode.");
            var paths = new HashSet<string>(incoming, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                bool touched = !string.IsNullOrEmpty(scene.path) && TouchesAsset(paths, prefix, scene.path);
                if (scene.isDirty && (!restoringMissingAssets || touched)) blockers.Add("Save unsaved scene changes in " +
                    (string.IsNullOrEmpty(scene.path) ? "the untitled scene" : scene.path) + ".");
                if (touched)
                    blockers.Add("Close the scene that would change on disk: " + scene.path);
            }
            foreach (var asset in Resources.FindObjectsOfTypeAll<UnityEngine.Object>())
            {
                if (!EditorUtility.IsPersistent(asset) || !EditorUtility.IsDirty(asset)) continue;
                string path = AssetDatabase.GetAssetPath(asset);
                if (restoringMissingAssets && !TouchesAsset(paths, prefix, path)) continue;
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
            if (TouchesPath(paths, prefix + path)) return true;
            if (!path.StartsWith("Packages/", StringComparison.Ordinal)) return false;
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            if (package == null || (package.source != PackageSource.Local && package.source != PackageSource.Embedded)) return false;
            string physical = Path.Combine(package.resolvedPath, path.Substring(package.assetPath.Length).TrimStart('/'));
            return TouchesPackageFile(paths, prefix, Path.GetDirectoryName(Application.dataPath), physical);
        }

        internal static bool TouchesPackageFile(HashSet<string> paths, string prefix, string project, string file)
        {
            // A file: package can be a sibling of the project in the same repository.
            string folder = Path.GetFullPath(project).Replace('\\', '/').TrimEnd('/') + "/";
            if (!folder.EndsWith("/" + prefix, StringComparison.OrdinalIgnoreCase)) return false;
            string root = folder.Substring(0, folder.Length - prefix.Length);
            string physical = Path.GetFullPath(file).Replace('\\', '/');
            return physical.StartsWith(root, StringComparison.OrdinalIgnoreCase) && TouchesPath(paths, physical.Substring(root.Length));
        }

        private static bool TouchesPath(HashSet<string> paths, string path)
        {
            if (paths.Contains(path)) return true;
            // Replacing a folder's GUID can reimport its children.
            for (;;)
            {
                if (paths.Contains(path + ".meta")) return true;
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
