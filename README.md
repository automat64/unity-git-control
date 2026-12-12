# Unity Git Control

## Project goal

Bring everyday Git work into the Unity Editor so artists and developers can review changes, commit their work, and sync with teammates in one window. The workflow takes inspiration from Unity Version Control (UVCS) and uses standard Git and Git LFS with your existing repository and hosting provider.

The Changes window groups an asset with its changed `.meta` file. Before a checkout, the package checks for unsaved scene edits that could be lost. You can still use the command line or another Git client on the same working tree.

![Pending Changes in the HarborDemo project. MooringSettings.json and its metadata are staged together, with the selected file’s diff beside the commit message.](Packages/com.unitygitcontrol.editor/Documentation~/images/pending-changes.png)

## Install

The package targets Unity 6.3 LTS on Windows. Use Git for Windows 2.48 or newer on the Editor's `PATH`. Install Git LFS if your project tracks LFS files or uses locks.

In **Window → Package Management → Package Manager**, choose **+ → Install package from git URL** and paste the URL for the **0.1.0-rc.5** release candidate.

```text
https://github.com/automat64/unity-git-control.git?path=/Packages/com.unitygitcontrol.editor#v0.1.0-rc.5
```

**Changes** checks GitHub once a day while open. Choose **Update** in the banner to install a newer release, or use **Window → Unity Git Control → Check for Updates** to check now. If you have an earlier version, paste the URL above once to get the checker. [Update settings and supported installs](Packages/com.unitygitcontrol.editor/Documentation~/index.md#check-for-updates)

To pick a specific release, paste its URL from the [changelog](Packages/com.unitygitcontrol.editor/CHANGELOG.md). Unity records the resolved commit in `Packages/packages-lock.json`. Commit that file and the updated project manifest to share the version with your team.

To follow development, omit `#v0.1.0-rc.5` from the URL. Select **Unity Git Control** in Package Manager and click **Update** to pick up newer commits on the default branch. [Updating Git packages](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-ui-update.html)

To develop the package itself, clone this repository and use **Install package from disk** to select [package.json](Packages/com.unitygitcontrol.editor/package.json).

## Make your first commit

1. Open a Unity project that's already in Git, then choose **Window → Unity Git Control → Changes**. The **Repository setup** panel flags a missing Git installation, repository or commit identity.
2. In **Pending Changes**, check the groups you want and click **Stage** above the commit message. Select a staged row to inspect the asset or its metadata.
3. Enter a message. **Commit selected** commits the checked staged groups and leaves other staged changes ready for later. Clear the selection to use **Commit all staged**.
4. Open **Incoming / Outgoing** when you're ready to share the local commit. **Fetch** updates the comparison, **Push** sends your commits, and **Pull** fast-forwards a clean checkout.

## Other workflows

- Inspect a file's history and diffs, open an external diff viewer, or switch between existing local branches.
- Revert tracked edits, restore a deleted asset, or permanently delete a reviewed untracked file and its metadata.
- Mark an LFS asset or file type lockable, see who holds a lock, and acquire or release your own lock on the remote.
- Preview a UnityYAMLMerge result for a conflicted text scene or prefab before applying it.

![History in HarborDemo, with the spring tide commit selected and its changes to TideSettings.json open below the commit list.](Packages/com.unitygitcontrol.editor/Documentation~/images/history.png)

Windows verification includes Unity 6000.3.10f1 and 6000.6.0f1. Azure Repos over HTTPS has been tested with two accounts for FBX transfer and lock contention. Hosted transfer and two-user locking on GitHub and GitLab still await verification. [User guide and tested environments](Packages/com.unitygitcontrol.editor/Documentation~/index.md)

See the [changelog](Packages/com.unitygitcontrol.editor/CHANGELOG.md) for recent changes, the [contributor instructions](AGENTS.md) to work on the package, and the [MIT license](LICENSE) for reuse.
