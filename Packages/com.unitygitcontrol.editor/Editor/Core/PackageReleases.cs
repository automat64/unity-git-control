using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace UnityGitControl.Core
{
    public static class PackageReleases
    {
        // Only accept the package's stable and rc.N SemVer forms for use in Git URLs.
        private const int MaxLength = 128;
        private const string Number = "(0|[1-9][0-9]*)";
        private static readonly Regex Version = new Regex(
            @"\A" + Number + @"\." + Number + @"\." + Number + @"(?:-rc\." + Number + @")?\z");

        private static Match Parse(string version) =>
            string.IsNullOrEmpty(version) || version.Length > MaxLength ? Match.Empty : Version.Match(version);

        public static bool IsValidVersion(string version) => Parse(version).Success;

        public static string NewerVersion(string installed, IEnumerable<(string tag, bool draft, bool prerelease)> releases)
        {
            var best = Parse(installed);
            if (!best.Success || releases == null) return null;
            bool allowRc = best.Groups[4].Success;
            string result = null;
            foreach (var release in releases)
            {
                string tag = release.tag;
                if (release.draft || string.IsNullOrEmpty(tag) || tag.Length > MaxLength + 1 || tag[0] != 'v') continue;
                var candidate = Parse(tag.Substring(1));
                if (!candidate.Success) continue;
                bool isRc = candidate.Groups[4].Success;
                if ((isRc && !allowRc) || (!isRc && release.prerelease)) continue;
                if (!IsNewer(candidate, best)) continue;
                best = candidate;
                result = candidate.Value;
            }
            return result;
        }

        private static bool IsNewer(Match candidate, Match current)
        {
            for (int i = 1; i <= 4; i++)
            {
                var next = candidate.Groups[i];
                var previous = current.Groups[i];
                // At the same major.minor.patch, a stable version outranks every rc.N.
                if (next.Success != previous.Success) return !next.Success;
                // Decimal components have no leading zeroes, so compare without integer overflow.
                if (next.Length != previous.Length) return next.Length > previous.Length;
                int order = string.CompareOrdinal(next.Value, previous.Value);
                if (order != 0) return order > 0;
            }
            return false;
        }
    }
}
