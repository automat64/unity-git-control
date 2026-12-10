using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace UnityGitControl.GitCli
{
    internal static class WorktreeFile
    {
        internal static string Hash(string file)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(file);
            return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        internal static string Resolve(string root, string path, bool allowMissing = false)
        {
            if (string.IsNullOrEmpty(path) || Path.IsPathRooted(path))
                throw new IOException("Choose a repository-relative regular file.");
            string[] parts = path.Split('/');
            if (parts.Any(part => part == "" || part == "." || part == ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new IOException("This path requires manual handling.");
            string file = root;
            foreach (string part in parts)
            {
                file = Path.Combine(file, part);
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Linked files and directories require manual handling.");
                }
                catch (FileNotFoundException) when (allowMissing) { }
                catch (DirectoryNotFoundException) when (allowMissing) { }
            }
            if (Directory.Exists(file)) throw new IOException("Choose a regular file.");
            return file;
        }
    }
}
