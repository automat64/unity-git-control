using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;
using UnityGitControl.Core;

namespace UnityGitControl.Editor
{
    public sealed partial class ChangesWindow
    {
        private Tab syncTab;
        private DropdownField remoteField;
        private TextField branchField;
        private Label syncContext, incomingLog, outgoingLog, syncResult;
        private Button fetch, push, pull;
        private Toolbar targetActions;
        private SyncComparison comparison;
        private bool syncRunning, inspecting, explicitTarget, refreshAfterTransfer;
        private RepositoryState inspectedState;
        private double nextInspection;

        private void CreateSyncTab(TabView tabs)
        {
            syncTab = new Tab("Incoming / Outgoing") { name = "sync-tab" };
            tabs.Add(syncTab);
            var scroll = new ScrollView();
            syncTab.Add(scroll);
            var target = WorkspaceUI.Box(scroll, "ugc-sync-target");
            WorkspaceUI.Cell(target, "ugc-section", "Remote target");
            remoteField = new DropdownField("Remote") { name = "sync-remote" };
            branchField = new TextField("Remote branch") { name = "sync-branch" };
            target.Add(remoteField);
            target.Add(branchField);
            remoteField.RegisterValueChangedCallback(_ => EditTarget());
            branchField.RegisterValueChangedCallback(_ => EditTarget());
            targetActions = new Toolbar();
            targetActions.Add(new ToolbarButton(() => InspectSync(true)) { text = "Inspect target", name = "inspect-sync" });
            targetActions.Add(new ToolbarButton(() => { explicitTarget = false; InspectSync(true); }) { text = "Use upstream", name = "sync-upstream" });
            target.Add(targetActions);
            syncContext = TextLabel();
            syncContext.name = "sync-context";
            scroll.Add(syncContext);
            var actions = new Toolbar();
            fetch = new ToolbarButton(() => Transfer("Fetch")) { text = "Fetch", name = "sync-fetch" };
            push = new ToolbarButton(() => Transfer("Push")) { text = "Push", name = "sync-push" };
            pull = new ToolbarButton(() => Transfer("Pull")) { text = "Pull (fast-forward only)", name = "sync-pull" };
            actions.Add(fetch); actions.Add(push); actions.Add(pull);
            scroll.Add(actions);
            syncResult = TextLabel(); syncResult.name = "sync-result";
            syncResult.AddToClassList("ugc-notice");
            scroll.Add(syncResult);
            var comparisonBody = WorkspaceUI.Box(scroll, "ugc-split");
            incomingLog = TransferColumn(comparisonBody, "Incoming", "sync-incoming");
            outgoingLog = TransferColumn(comparisonBody, "Outgoing", "sync-outgoing");
            ShowComparison(null);
            tabs.schedule.Execute(() =>
            {
                UpdateSyncControls();
                if (tabs.activeTab == syncTab && !syncRunning && !inspecting && !RepositorySession.Busy &&
                    (refreshAfterTransfer || EditorApplication.timeSinceStartup >= nextInspection || inspectedState != RepositorySession.State) && (!explicitTarget || comparison != null))
                    InspectSync(false);
            }).Every(500);
        }

        private static Label TransferColumn(VisualElement parent, string title, string id)
        {
            var column = WorkspaceUI.Box(parent, "ugc-transfer-column");
            WorkspaceUI.Cell(column, "ugc-section", title);
            var label = TextLabel();
            label.name = id;
            column.Add(label);
            return label;
        }

        private void EditTarget()
        {
            explicitTarget = true;
            ShowComparison(null);
            syncResult.text = "Inspect the selected remote and branch to enable transfers.";
        }

        private void ShowComparison(SyncComparison c)
        {
            comparison = c;
            UpdateSyncControls();
            bool valid = c?.TrackingRef != null;
            incomingLog.text = outgoingLog.text = "Inspect a target to compare commits.";
            if (c == null) { syncContext.text = "No inspected target."; return; }
            remoteField.choices = c.Remotes.ToList();
            remoteField.SetValueWithoutNotify(c.Remote ?? "");
            branchField.SetValueWithoutNotify(c.Branch ?? "");
            if (!valid)
            {
                syncContext.text = c.Remotes.Count == 0 ? "No remotes configured. Add a remote with Git, then inspect again."
                    : "No remote upstream selected. Choose a remote, enter a branch and inspect it.";
                return;
            }
            string target = c.Remote + "/" + c.Branch;
            string head = c.Local.Head == "(initial)" ? "no commits" : c.Local.Head.Substring(0, 8);
            syncContext.text = c.Local.Branch + " @ " + head + " → " + target + "\n" +
                (c.Tip == null ? "Remote tip unknown. Fetch to check an existing branch. A push can create it."
                    : "Cached remote tip " + c.Tip.Substring(0, 8) + " · " + c.Ahead + " ahead · " + c.Behind + " behind" +
                      (c.Ahead > 0 && c.Behind > 0 ? " · Diverged" : "") + "\nFetch to check for newer remote changes.");
            if (!c.CanPushEndpoint) syncContext.text += "\nPush requires a single matching fetch and push URL.";
            if (c.Tip != null && c.Local.Head != "(initial)")
            {
                incomingLog.text = c.Behind == 0 ? "No incoming commits" : c.Incoming;
                outgoingLog.text = c.Ahead == 0 ? "No outgoing commits" : c.Outgoing;
            }
            else incomingLog.text = outgoingLog.text = "Comparison unavailable.";
        }

        private void UpdateSyncControls()
        {
            bool idle = !syncRunning && !RepositorySession.Busy;
            bool valid = idle && comparison?.TrackingRef != null;
            bool attached = valid && comparison.Local.Branch != "(detached)" && comparison.Local.Head != "(initial)";
            targetActions.SetEnabled(idle && !inspecting);
            fetch.SetEnabled(valid);
            push.SetEnabled(attached && comparison.CanPushEndpoint);
            pull.SetEnabled(attached);
        }

        private async void InspectSync(bool manual)
        {
            if (syncRunning || inspecting || RepositorySession.Busy) return;
            int version = viewVersion;
            string remote = explicitTarget ? remoteField.value : null;
            string branch = explicitTarget ? branchField.value : null;
            inspecting = true;
            inspectedState = RepositorySession.State;
            bool fresh = manual || refreshAfterTransfer;
            refreshAfterTransfer = false;
            UpdateSyncControls();
            try
            {
                if (explicitTarget && (string.IsNullOrEmpty(remote) || string.IsNullOrEmpty(branch)))
                    throw new InvalidOperationException("Choose a remote and enter its branch.");
                var result = await RepositorySession.ReadComparison(remote, branch, fresh);
                if (version != viewVersion || syncRunning || (explicitTarget && (remote != remoteField.value || branch != branchField.value))) return;
                ShowComparison(result);
                if (manual) syncResult.text = "Comparison refreshed from local refs.";
            }
            catch (OperationCanceledException) { /* A foreground action superseded this read. */ }
            catch (Exception ex)
            {
                if (version == viewVersion) { ShowComparison(null); syncResult.text = ex.Message; }
            }
            finally
            {
                inspecting = false;
                nextInspection = EditorApplication.timeSinceStartup + 30;
                if (version == viewVersion) UpdateSyncControls();
            }
        }

        private async void Transfer(string action)
        {
            if (comparison == null || syncRunning) return;
            int version = viewVersion;
            var target = comparison;
            syncTab.SetEnabled(false);
            syncRunning = true;
            syncResult.text = action + " in progress…";
            try
            {
                string result;
                if (action == "Pull") result = await RepositorySession.Pull(target);
                else if (action == "Push") result = await RepositorySession.RunSync(git => git.Push(target));
                else
                {
                    var fetched = await RepositorySession.RunSync(git => git.Fetch(target));
                    result = "Fetched " + fetched.Remote + "/" + fetched.Branch + " at " + DateTime.Now.ToString("T") + ".";
                }
                if (version == viewVersion) syncResult.text = result;
            }
            catch (Exception ex) { if (version == viewVersion) syncResult.text = ex.Message; }
            finally
            {
                syncRunning = false;
                if (version == viewVersion)
                {
                    syncTab.SetEnabled(true);
                    refreshAfterTransfer = true;
                    InspectSync(false);
                }
            }
        }
    }
}
