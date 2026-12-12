using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor.PackageManager;
using UnityGitControl.Core;

namespace UnityGitControl.Editor
{
    internal static class GitHubReleases
    {
        internal const string Name = "com.unitygitcontrol.editor";
        internal const string Repository = "https://github.com/automat64/unity-git-control";
        internal const string GitUrl = Repository + ".git?path=/Packages/" + Name;
        // The latest-release endpoint omits release candidates.
        private const string Feed = "https://api.github.com/repos/automat64/unity-git-control/releases?per_page=100";

        internal static string InstalledVersion()
        {
            var package = PackageInfo.FindForAssetPath("Packages/" + Name + "/package.json");
            return package != null && SupportsInstall(package.source, package.isDirectDependency, package.packageId, package.version)
                ? package.version : null;
        }

        internal static bool SupportsInstall(PackageSource source, bool direct, string id, string version)
        {
            if (source != PackageSource.Git || !direct || !PackageReleases.IsValidVersion(version)) return false;
            const string official = Name + "@" + GitUrl;
            return id == official || id == official + "#v" + version;
        }

        [DataContract]
        private sealed class Release
        {
            [DataMember(Name = "tag_name", IsRequired = true)] public string Tag { get; set; }
            [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
            [DataMember(Name = "prerelease", IsRequired = true)] public bool Prerelease { get; set; }
        }

        internal static string Parse(string installed, Stream response)
        {
            var releases = (Release[])new DataContractJsonSerializer(typeof(Release[])).ReadObject(response);
            if (releases == null) throw new InvalidDataException("Missing release list.");
            return PackageReleases.NewerVersion(installed, releases.Where(r => r != null)
                .Select(r => (r.Tag, r.Draft, r.Prerelease)));
        }

        internal static async Task<string> FindUpdate(string installed, CancellationToken token)
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(15),
                MaxResponseContentBufferSize = 4 * 1024 * 1024
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("UnityGitControl");
            using var response = await client.GetAsync(Feed, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            return Parse(installed, stream);
        }

        internal static async Task Install(string version, CancellationToken token)
        {
            // Use only our package path and a validated version. Never install an API-supplied URL.
            var request = Client.Add(GitUrl + "#v" + version);
            while (!request.IsCompleted) await Task.Delay(100, token);
            if (request.Status != StatusCode.Success || request.Result?.name != Name || request.Result.version != version)
                throw new IOException("Package Manager could not confirm the requested update.");
        }
    }
}
