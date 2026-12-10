using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    public sealed class LockRules
    {
        private const string Attributes = ".gitattributes";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string project;
        public LockRules(string project) { this.project = project; }

        internal static string Pattern(string path, bool byExtension)
        {
            var pattern = new StringBuilder();
            if (byExtension)
            {
                string extension = Path.GetExtension(path);
                if (extension.Length < 2) throw new IOException("Choose a file with an extension.");
                pattern.Append('*');
                foreach (char ch in extension)
                {
                    if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z'))
                        pattern.Append('[').Append(char.ToLowerInvariant(ch)).Append(char.ToUpperInvariant(ch)).Append(']');
                    else AppendLiteral(pattern, ch);
                }
            }
            else
            {
                pattern.Append('/');
                foreach (char ch in path) AppendLiteral(pattern, ch);
            }
            // C-quoting preserves whitespace. Git unquotes before matching the glob.
            return "\"" + pattern.ToString().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\" lockable";
        }

        private static void AppendLiteral(StringBuilder pattern, char ch)
        {
            if ("*?[]\\".IndexOf(ch) >= 0) pattern.Append('\\');
            pattern.Append(ch);
        }

        private static string Values(string root, string path) => GitProcess.Run(root,
            "check-attr -z filter lockable -- " + GitProcess.Arg(path), CancellationToken.None);

        private static byte[] Bytes(Stream stream)
        {
            if (stream.Length > 4 * 1024 * 1024) throw new IOException("Review this large .gitattributes file manually.");
            using var data = new MemoryStream();
            stream.CopyTo(data);
            return data.ToArray();
        }

        private static string Digest(byte[] bytes)
        {
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        private static string Decode(byte[] bytes)
        {
            try
            {
                string text = Utf8.GetString(bytes);
                if (!text.Contains("\0")) return text;
            }
            catch (DecoderFallbackException) { }
            throw new IOException("The root .gitattributes must be a UTF-8 text file.");
        }

        public LockRuleReview Review(string path, bool byExtension)
        {
            var state = new GitStatusReader(project).Read(CancellationToken.None);
            if (!path.StartsWith(state.ProjectPrefix + "Assets/", StringComparison.Ordinal))
                throw new IOException("Select a file in this project's Assets folder.");
            string asset = WorktreeFile.Resolve(state.Root, path);
            string owner = GitProcess.Run(Path.GetDirectoryName(asset), "rev-parse --show-toplevel", CancellationToken.None).TrimEnd('\r', '\n');
            if (owner != state.Root) throw new IOException("This asset belongs to a nested repository. Edit its attributes in that repository.");
            string file = WorktreeFile.Resolve(state.Root, Attributes, allowMissing: true);
            var entry = state.Groups.SelectMany(group => group.Members).FirstOrDefault(item => item.Path == Attributes || item.OriginalPath == Attributes);
            if (entry != null && (entry.Conflict || entry.XY.Contains("D") || entry.XY.Contains("R") || entry.XY.Contains("T")))
                throw new IOException("Resolve the deletion, replacement or conflict on .gitattributes before editing rules.");
            string staged = GitProcess.Run(state.Root, "ls-files --stage -z -- .gitattributes", CancellationToken.None);
            if (staged.Length > 0 && (!File.Exists(file) || !staged.StartsWith("100", StringComparison.Ordinal) ||
                !staged.EndsWith(" 0\t.gitattributes\0", StringComparison.Ordinal)))
                throw new IOException("The indexed .gitattributes must have a regular working file before editing rules.");
            byte[] original = null;
            if (File.Exists(file))
            {
                using var stream = File.OpenRead(file);
                original = Bytes(stream);
            }
            string rule = Pattern(path, byExtension);
            string text = original == null ? "" : Decode(original);
            string values = Values(state.Root, path);
            bool isSet = values.EndsWith("\0lockable\0set\0", StringComparison.Ordinal);
            var lines = text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#');
            bool sameRule = byExtension ? lines.LastOrDefault() == rule : isSet && lines.Contains(rule);
            if (sameRule && !isSet) throw new IOException("A higher-priority Git attribute rule overrides this path.");
            return new LockRuleReview(state, path, byExtension, rule, original == null ? null : Digest(original),
                !sameRule, values.StartsWith(path + "\0filter\0lfs\0", StringComparison.Ordinal));
        }

        public string Apply(LockRuleReview review)
        {
            var now = Review(review.Path, review.ByExtension);
            if (now.Root != review.Root || now.Head != review.Head || now.Branch != review.Branch || now.Rule != review.Rule ||
                now.AttributesHash != review.AttributesHash || now.NeedsChange != review.NeedsChange || now.UsesLfs != review.UsesLfs)
                throw Stale();
            if (!now.NeedsChange) return "The reviewed lockable rule is already effective.";
            string file = WorktreeFile.Resolve(now.Root, Attributes, allowMissing: true);
            bool create = now.AttributesHash == null;
            using var stream = new FileStream(file, create ? FileMode.CreateNew : FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            byte[] original = Bytes(stream);
            if (!create && Digest(original) != now.AttributesHash) throw Stale();
            string text = Decode(original);
            string eol = text.Contains("\r\n") ? "\r\n" : "\n";
            byte[] suffix = Utf8.GetBytes((text.Length > 0 && !text.EndsWith("\n", StringComparison.Ordinal) ? eol : "") + now.Rule + eol);
            try
            {
                stream.Write(suffix, 0, suffix.Length);
                stream.Flush(true);
                if (!Values(now.Root, now.Path).EndsWith("\0lockable\0set\0", StringComparison.Ordinal))
                    throw new IOException("A higher-priority Git attribute rule overrides this path. Inspect its directory rules and Git info/attributes.");
            }
            catch
            {
                stream.SetLength(original.Length);
                stream.Flush(true);
                stream.Dispose();
                if (create && new FileInfo(file).Length == 0) File.Delete(file);
                throw;
            }
            return "Updated the root .gitattributes. Review it in Pending Changes, then commit and push to share this rule.";
        }

        private static IOException Stale() => new IOException("The repository or .gitattributes changed. Review the rule again.");
    }
}
