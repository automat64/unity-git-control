using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    internal static class UntrackedFiles
    {
        internal static LocalReview Review(RepositoryState state, string[] selection, CancellationToken token)
        {
            var group = selection.Length == 1 ? state.Groups.FirstOrDefault(g => g.Path == selection[0]) : null;
            if (group == null || !group.IsUntracked) throw new IOException("Only a wholly untracked file can be deleted here. Refresh Pending Changes.");
            var paths = group.Members.Select(p => p.Path).ToArray();
            bool unityAsset = group.Path.StartsWith(state.ProjectPrefix + "Assets/", StringComparison.Ordinal) ||
                              group.Path.StartsWith(state.ProjectPrefix + "Packages/", StringComparison.Ordinal);
            if (unityAsset)
            {
                foreach (string partner in new[] { group.Path, group.Path + ".meta" })
                {
                    string file = WorktreeFile.Resolve(state.Root, partner, allowMissing: true);
                    if (File.Exists(file) && !paths.Contains(partner, StringComparer.Ordinal))
                        throw new IOException("The asset and its metadata must both be untracked to delete this group.");
                }
                string tracked = GitProcess.Run(state.Root, "ls-files -z -- " + GitProcess.Arg(group.Path) + " " +
                    GitProcess.Arg(group.Path + ".meta"), token, gitOptions: GitProcess.LiteralPathspecs);
                if (tracked.Length != 0) throw new IOException("This group contains tracked files.");
            }
            string[] hashes = paths.Select(p => WorktreeFile.Hash(WorktreeFile.Resolve(state.Root, p))).ToArray();
            return new LocalReview(LocalAction.Delete, state, "", "", "", selection, paths, paths, false, hashes);
        }

        internal static string Delete(LocalReview review, string index)
        {
            // Hold each exact file outside the worktree until every member matches the confirmation.
            string temp = index + ".ugc-delete-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(temp);
            var moved = new List<(string Original, string Backup)>();
            try
            {
                for (int i = 0; i < review.Paths.Count; i++)
                {
                    string file = WorktreeFile.Resolve(review.Root, review.Paths[i]);
                    string backup = Path.Combine(temp, i.ToString());
                    File.Move(file, backup);
                    moved.Add((file, backup));
                    if (WorktreeFile.Hash(backup) != review.WorkingHashes[i])
                        throw new IOException("The file changed. Refresh and confirm deletion again.");
                }
            }
            catch
            {
                foreach (var item in moved.AsEnumerable().Reverse())
                {
                    try { File.Move(item.Backup, item.Original); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        throw new IOException("Deletion stopped. Recover the original files from " + temp, ex);
                    }
                }
                Directory.Delete(temp);
                throw;
            }
            try
            {
                foreach (var item in moved) DeleteBackup(item.Backup);
                Directory.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new IOException("Removed the reviewed files from the worktree. Remaining copies are at " + temp, ex);
            }
            return "Permanently deleted " + string.Join(", ", review.Paths) + ".";
        }

        private static void DeleteBackup(string path)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || (File.GetAttributes(path) & FileAttributes.ReadOnly) == 0)
            {
                File.Delete(path);
                return;
            }
            // Unlink only this name. Clearing ReadOnly would also change other hard links.
            const uint deleteAccess = 0x10000, openExisting = 3;
            const int fileDispositionInfoEx = 21;
            const uint delete = 1, posixSemantics = 2, ignoreReadonly = 16;
            uint flags = delete | posixSemantics | ignoreReadonly;
            using var handle = CreateFileW(path, deleteAccess, FileShare.Read | FileShare.Delete, IntPtr.Zero,
                openExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid || !SetFileInformationByHandle(handle, fileDispositionInfoEx, ref flags, sizeof(uint)))
                throw new IOException("Could not remove the read-only backup.", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
            IntPtr security, uint disposition, uint attributes, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref uint info, uint size);
    }
}
