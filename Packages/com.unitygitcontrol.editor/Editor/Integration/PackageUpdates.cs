using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityGitControl.Core;

namespace UnityGitControl.Editor
{
    // One coordinator for all Changes windows. EditorPrefs and UPM are accessed on the Editor thread.
    internal sealed class PackageUpdates : IDisposable
    {
        private const string Preference = "UnityGitControl.CheckForUpdates";
        internal static readonly PackageUpdates Shared = CreateShared();

        private static PackageUpdates CreateShared()
        {
            var service = new PackageUpdates(Preference, GitHubReleases.InstalledVersion,
                GitHubReleases.FindUpdate, GitHubReleases.Install);
            AssemblyReloadEvents.beforeAssemblyReload += service.Dispose;
            EditorApplication.quitting += service.Dispose;
            return service;
        }

        private readonly string preference;
        private readonly Func<string> installed;
        private readonly Func<string, CancellationToken, Task<string>> fetch;
        private readonly Func<string, CancellationToken, Task> install;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private bool manual, disposed;
        internal string Available { get; private set; }
        internal string Current { get; private set; }
        internal string Notice { get; private set; }
        internal bool Checking { get; private set; }
        internal bool Installing { get; private set; }
        internal event Action Changed;

        internal PackageUpdates(string preference, Func<string> installed,
            Func<string, CancellationToken, Task<string>> fetch, Func<string, CancellationToken, Task> install)
        {
            this.preference = preference;
            this.installed = installed;
            this.fetch = fetch;
            this.install = install;
        }

        internal bool Automatic
        {
            get => EditorPrefs.GetBool(preference, true);
            set
            {
                EditorPrefs.SetBool(preference, value);
                if (!value && !manual && !Installing) Show(null, null);
            }
        }

        private void Show(string version, string notice)
        {
            Available = version;
            Notice = notice;
            Changed?.Invoke();
        }

        private string CacheKey => preference + "." + Current;

        private void Remember(DateTime utc, string version) =>
            EditorPrefs.SetString(CacheKey, utc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + version);

        private string Validate(string version) =>
            PackageReleases.NewerVersion(Current, new[] { ("v" + version, false, false) });

        internal async Task Check(bool explicitRequest, DateTime utc)
        {
            if (disposed || Installing || (!explicitRequest && !Automatic)) return;
            if (Checking)
            {
                // A manual check can join an automatic request already in flight.
                if (explicitRequest) { manual = true; Show(null, "Checking GitHub for updates…"); }
                return;
            }

            string version = installed();
            if (version == null)
            {
                if (explicitRequest) Show(null, "This installation is managed separately. Use the official Git URL or a release tag to enable updates.");
                else if (Available != null) Show(null, null);
                return;
            }
            if (version != Current) { manual = false; Show(null, null); }
            Current = version;
            if (!explicitRequest)
            {
                var cached = EditorPrefs.GetString(CacheKey, "").Split('|');
                if (cached.Length == 2 && long.TryParse(cached[0], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
                    && ticks <= utc.Ticks && utc.Ticks - ticks < TimeSpan.TicksPerDay)
                {
                    if (!manual && Available == null && cached[1].Length > 0) Show(Validate(cached[1]), null);
                    return;
                }
            }

            manual = explicitRequest;
            Checking = true;
            Remember(utc, null); // Throttle failed attempts and domain reloads too.
            Show(null, manual ? "Checking GitHub for updates…" : null);
            string latest = null;
            string message = null;
            try
            {
                latest = Validate(await fetch(Current, lifetime.Token));
                if (!disposed && installed() == Current)
                {
                    Remember(utc, latest);
                    if (manual && latest == null) message = "Unity Git Control " + Current + " is up to date.";
                }
                else latest = null;
            }
            catch (Exception)
            {
                // An unavailable release feed should never interrupt Git work or log private diagnostics.
                latest = null;
                if (manual) message = "Could not check GitHub for updates. Try again later.";
            }
            finally
            {
                Checking = false;
                if (!disposed && (manual || Automatic)) Show(latest, message);
            }
        }

        internal void Dismiss(DateTime utc)
        {
            if (Checking || Installing) return;
            if (Available != null) Remember(utc, null);
            manual = false;
            Show(null, null);
        }

        internal async Task Update()
        {
            if (disposed || Checking || Installing || Available == null) return;
            if (installed() != Current || Validate(Available) == null)
            {
                Show(null, "The installed package changed. Check for updates again.");
                return;
            }
            if (RepositorySession.Busy || EditorApplication.isPlayingOrWillChangePlaymode ||
                EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                Show(Available, "Finish Git operations and return to idle Edit Mode before updating.");
                return;
            }
            string target = Available;
            Installing = true;
            Show(null, "Updating Unity Git Control to " + target + "…");
            string message;
            try
            {
                await install(target, lifetime.Token);
                if (disposed) return;
                EditorPrefs.DeleteKey(CacheKey);
                message = "Package Manager accepted " + target + ". Unity may reload scripts.";
                target = null;
            }
            catch (Exception)
            {
                message = "Update failed. Check Package Manager and try again.";
            }
            finally { Installing = false; }
            if (!disposed) Show(target, message);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            EditorApplication.quitting -= Dispose;
            Changed = null;
            lifetime.Cancel();
            lifetime.Dispose();
        }
    }
}
