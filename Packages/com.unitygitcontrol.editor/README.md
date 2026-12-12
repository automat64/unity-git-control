# Unity Git Control

Unity Git Control brings everyday Git work into the Unity Editor. Artists and developers can review assets and their metadata together, commit changes, and sync with teammates from one dockable window. The package uses standard Git and Git LFS with your repository's configured remotes and credentials.

## Install

1. Use Unity 6.3 LTS on Windows with Git for Windows 2.48 or newer on the Editor's PATH. For repositories using LFS, install Git LFS and enable its filters. From the project directory, check `git --version`, `git status` and `git lfs version`.
2. In **Window → Package Management → Package Manager**, choose **+ → Install package from git URL**. Paste `https://github.com/automat64/unity-git-control.git?path=/Packages/com.unitygitcontrol.editor#v0.1.0-rc.5` for this release candidate, or copy another public version's URL from the [changelog](CHANGELOG.md). Commit the project's updated manifest and lock file to share that revision. [Unity Git dependencies](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-git.html)
3. For local development, choose **Install package from disk** and select this directory's `package.json`. Open **Window → Unity Git Control → Changes** in a Unity project inside a Git working tree.

For a private SSH repository, give each collaborator read access and register their public SSH key with the host. On each machine, check that `git ls-remote <clone-url>` succeeds before installing in Unity. Load passphrase-protected keys into an SSH agent accessible to the Editor. The revision after `#` can also be a full commit hash that has been pushed to the repository. [Unity's private Git dependency instructions](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-git.html)

## Updates

When a newer GitHub release is available, the **Changes** window offers **Update**, **Release notes** and **Remind me later**. You can also use **Window → Unity Git Control → Check for Updates**. [Update settings and supported installs](Documentation~/index.md#check-for-updates)

## First commit

In **Pending Changes**, check the asset groups you want and click **Stage** above the commit message. Select a staged row to inspect the asset or its metadata. Enter a message and choose **Commit selected** to commit the checked staged groups. Other staged groups stay in the index. To commit everything staged, clear the selection and choose **Commit all staged**. Open **Incoming / Outgoing** to review and push the local commit.

![A staged Unity asset and its metadata in Pending Changes, with a diff of the selected asset.](Documentation~/images/pending-changes.png)

The [user guide](Documentation~/index.md) covers setup, locks, conflicts, checkout safety and tested environments. See the [changelog](CHANGELOG.md) for recent changes.
