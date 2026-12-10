using System;
using System.Collections.Generic;
using System.IO;
using UnityGitControl.Core;

namespace UnityGitControl.GitCli
{
    public static class PorcelainStatus
    {
        public static RepositoryState Parse(string text, string root, string prefix, string operation)
        {
            string branch = null, head = null, upstream = null;
            var paths = new List<ChangedPath>();
            var records = text.Split('\0');
            if (records[records.Length - 1].Length != 0) throw Invalid();
            for (int i = 0; i < records.Length - 1; i++)
            {
                string record = records[i];
                if (record.StartsWith("# ", StringComparison.Ordinal))
                {
                    if (record.StartsWith("# branch.head ", StringComparison.Ordinal)) branch = record.Substring(14);
                    if (record.StartsWith("# branch.oid ", StringComparison.Ordinal)) head = record.Substring(13);
                    if (record.StartsWith("# branch.upstream ", StringComparison.Ordinal)) upstream = record.Substring(18);
                    continue;
                }
                if (record.Length < 3 || record[1] != ' ') throw Invalid();
                char kind = record[0];
                if (kind == '!') continue;
                if (kind == '?')
                {
                    paths.Add(new ChangedPath(record.Substring(2), "??", false, null, null));
                    continue;
                }

                int count;
                switch (kind)
                {
                    case '1': count = 9; break;
                    case '2': count = 10; break;
                    case 'u': count = 11; break;
                    default: throw Invalid();
                }
                // Limit splits so all spaces in the last field remain part of the path.
                var fields = record.Split(new[] { ' ' }, count, StringSplitOptions.None);
                if (fields.Length != count || fields[1].Length != 2 || fields[count - 1].Length == 0)
                    throw Invalid();
                string original = null;
                if (kind == '2')
                {
                    if (++i >= records.Length - 1 || records[i].Length == 0) throw Invalid();
                    original = records[i];
                }
                paths.Add(new ChangedPath(fields[count - 1], fields[1], kind == 'u', original, fields[2], kind == 'u' ? null : fields[4]));
            }
            if (string.IsNullOrEmpty(head) || string.IsNullOrEmpty(branch)) throw Invalid();
            return new RepositoryState(root, prefix, branch, head, upstream, operation, paths);
        }

        private static InvalidDataException Invalid() =>
            new InvalidDataException("Git returned incomplete or unrecognized status data. Refresh and check your Git version.");
    }
}
