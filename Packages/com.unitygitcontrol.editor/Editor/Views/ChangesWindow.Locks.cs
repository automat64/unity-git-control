using System;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;
using UnityGitControl.Core;

namespace UnityGitControl.Editor
{
    public sealed partial class ChangesWindow
    {
        private DropdownField lockRemote, ownedFile;
        private Label lockNotice, lockList, lockSelection;
        private Button acquire, release;
        private bool checkingLocks, checkingEligibility;
        private string inspectedAsset, eligibilityHint;
        private LockSnapshot eligibilitySnapshot;

        private void CreateLocks(TabView tabs)
        {
            var tab = new Tab("File Locks") { name = "locks-tab" };
            tabs.Add(tab);
            var body = new ScrollView(); tab.Add(body);
            WorkspaceUI.Cell(body, "ugc-section", "Git LFS file locks");
            lockRemote = new DropdownField("Remote") { name = "lock-remote" }; body.Add(lockRemote);
            lockRemote.RegisterValueChangedCallback(_ => ClearLocks("Refresh to verify ownership on this remote."));
            body.Add(new Button(() => RunLockAction(null)) { name = "refresh-locks", text = "Refresh locks" });
            lockNotice = TextLabel(); lockNotice.name = "lock-notice"; body.Add(lockNotice);
            lockList = TextLabel(); lockList.name = "lock-list"; body.Add(lockList);
            WorkspaceUI.Cell(body, "ugc-section", "Selected Project asset");
            lockSelection = TextLabel(); lockSelection.name = "lock-selection"; body.Add(lockSelection);
            CreateLockRuleControls(body);
            acquire = new Button(() => RunLockAction(true)) { name = "acquire-lock", text = "Lock selected asset" }; body.Add(acquire);
            WorkspaceUI.Cell(body, "ugc-section", "Your locks");
            ownedFile = new DropdownField("File") { name = "owned-lock" };
            body.Add(ownedFile);
            release = new Button(() => RunLockAction(false)) { name = "release-lock", text = "Release selected lock" }; body.Add(release);
            lockNotice.text = "Refresh to read locks from a configured remote.";
            tabs.activeTabChanged += (_, active) =>
            {
                if (active == tab && lockRemote.choices.Count == 0) LoadLockRemotes();
            };
            tab.schedule.Execute(() =>
            {
                if (tabs.activeTab == tab) UpdateLockControls();
            }).Every(400);
            UpdateLockControls();
        }

        private string SelectedLockPath()
        {
            var state = RepositorySession.State;
            if (state == null || Selection.assetGUIDs.Length != 1) return null;
            string file = AssetDatabase.GUIDToAssetPath(Selection.assetGUIDs[0]);
            return file.StartsWith("Assets/", StringComparison.Ordinal) && !AssetDatabase.IsValidFolder(file) ? state.ProjectPrefix + file : null;
        }

        private void UpdateLockControls()
        {
            var snapshot = RepositorySession.Locks;
            bool valid = snapshot != null && snapshot.Remote == lockRemote.value;
            bool idle = !checkingLocks && !RepositorySession.Busy;
            string path = SelectedLockPath();
            UpdateLockRuleControls(path, idle);
            if (idle && valid && path != null && snapshot.Find(path) == null && !checkingEligibility &&
                (inspectedAsset != path || eligibilitySnapshot != snapshot)) InspectLockable(snapshot, path);
            bool eligible = valid && !checkingEligibility && inspectedAsset == path && eligibilitySnapshot == snapshot && eligibilityHint == null;
            lockSelection.text = path == null ? "Select one file in the Project window." : path +
                (valid && path == inspectedAsset && eligibilitySnapshot == snapshot && eligibilityHint != null ? "\n" + eligibilityHint : "");
            acquire.SetEnabled(idle && eligible && path != null && snapshot.Find(path) == null);
            release.SetEnabled(idle && valid && ownedFile.value != null && snapshot.Find(ownedFile.value)?.Mine == true);
            if (!valid) lockList.text = "Ownership unknown. Refresh to check the server.";
        }

        private async void InspectLockable(LockSnapshot snapshot, string path)
        {
            checkingEligibility = true;
            int version = viewVersion;
            try { eligibilityHint = await RepositorySession.RunLocks(git => git.Eligibility(snapshot, path)); }
            catch (Exception ex) { eligibilityHint = ex.Message; }
            finally
            {
                if (version == viewVersion) { eligibilitySnapshot = snapshot; inspectedAsset = path; }
                checkingEligibility = false;
            }
        }

        private void ClearLocks(string notice)
        {
            RepositorySession.SetLocks(null);
            ownedFile.choices.Clear(); ownedFile.SetValueWithoutNotify("");
            lockNotice.text = notice;
            UpdateLockControls();
        }

        private async void LoadLockRemotes()
        {
            if (checkingLocks || RepositorySession.Busy) return;
            int version = viewVersion;
            checkingLocks = true;
            try
            {
                var names = await RepositorySession.RunLocks(git => git.Remotes());
                if (version != viewVersion) return;
                lockRemote.choices = names.ToList();
                string upstream = RepositorySession.State?.Upstream;
                lockRemote.SetValueWithoutNotify(names.FirstOrDefault(n => upstream?.StartsWith(n + "/", StringComparison.Ordinal) == true)
                    ?? (names.Length == 1 ? names[0] : ""));
                ClearLocks(names.Length == 0 ? "No Git remotes configured." : "Choose a remote and refresh to verify ownership.");
            }
            catch (Exception ex) { if (version == viewVersion) ClearLocks(ex.Message); }
            finally { checkingLocks = false; }
        }

        private async void RunLockAction(bool? acquiring)
        {
            if (checkingLocks || RepositorySession.Busy) return;
            string remote = lockRemote.value;
            if (string.IsNullOrEmpty(remote)) { LoadLockRemotes(); return; }
            var expected = RepositorySession.Locks;
            string path = acquiring == true ? SelectedLockPath() : ownedFile.value;
            if (acquiring.HasValue && (expected == null || expected.Remote != remote || string.IsNullOrEmpty(path))) return;
            int version = viewVersion;
            checkingLocks = true;
            lockRemote.SetEnabled(false);
            ClearLocks(acquiring.HasValue ? "Contacting the lock server…" : "Verifying remote ownership…");
            try
            {
                var result = await RepositorySession.RunLocks(git =>
                {
                    string notice = "";
                    LockSnapshot snapshot;
                    if (!acquiring.HasValue) snapshot = git.Read(remote);
                    else
                    {
                        try { snapshot = git.Change(expected, path, acquiring.Value); notice = acquiring.Value ? "Lock acquired. " : "Lock released. "; }
                        catch (Exception ex)
                        {
                            notice = ex.Message + " ";
                            try { snapshot = git.Read(remote); }
                            catch (Exception readError) { throw new InvalidOperationException(notice + "Ownership unknown. " + readError.Message); }
                        }
                    }
                    return (snapshot, notice);
                });
                if (version != viewVersion) return;
                RepositorySession.SetLocks(result.snapshot);
                lockNotice.text = result.notice + "Checked " + remote + " at " + result.snapshot.CheckedUtc.ToLocalTime().ToString("T") + ".";
                lockList.text = result.snapshot.Locks.Count == 0 ? "No locks reported." : string.Join("\n",
                    result.snapshot.Locks.Select(item => item.Path + "   ·   " + (item.Mine ? "Yours" : "Other owner") + "   " + item.Owner));
                ownedFile.choices = result.snapshot.Locks.Where(entry => entry.Mine).Select(entry => entry.Path).ToList();
                ownedFile.SetValueWithoutNotify(ownedFile.choices.FirstOrDefault() ?? "");
            }
            catch (Exception ex) { if (version == viewVersion) ClearLocks(ex.Message); }
            finally
            {
                checkingLocks = false;
                if (version == viewVersion) { lockRemote.SetEnabled(true); UpdateLockControls(); }
            }
        }
    }
}
