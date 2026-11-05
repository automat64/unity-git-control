# Unity Git Control

Review changes, commit and synchronize a Unity project from a dockable Editor window. The package uses the installed Git and Git LFS clients with the repository's configured remotes and credentials.

## Install the candidate

1. Use Unity 6.3 LTS on Windows with Git for Windows 2.48 or newer on the Editor's PATH. For repositories using LFS, install Git LFS and enable its filters. From the project directory, check `git --version`, `git status` and `git lfs version`.
2. In **Window → Package Management → Package Manager**, choose **+ → Install package from git URL**. Take the clone URL of a repository containing the tagged candidate and append `?path=/Packages/com.unitygitcontrol.editor#v0.1.0-rc.2`. For a local Git repository use `git+file:///…` as the URL prefix. Commit the consuming project's package manifest and package lock when sharing the installation. [Unity Git dependency syntax](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-git.html)
3. For local development choose **Install package from disk** and select this directory's `package.json`. Open **Window → Unity Git Control → Changes**.

For a private SSH repository, give each collaborator read access and register their public SSH key with the host. On each machine, check that `git ls-remote <clone-url>` succeeds before installing in Unity. Load passphrase-protected keys into an SSH agent accessible to the Editor. The revision after `#` can also be a full commit hash that has been pushed to the repository. [Unity's private Git dependency instructions](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-git.html)

## First commit

In **Pending Changes**, select an edited asset. Check the asset and metadata statuses in the selection details, then choose **Stage…** and apply the reviewed paths. Enter a message, choose **Commit…** and check everything already staged in the repository. A local commit includes the entire index. Use **Incoming / Outgoing** to inspect the target before pushing.

The [user guide](Documentation~/index.md) covers setup, locks, conflicts, checkout safety and tested environments. See the [changelog](CHANGELOG.md) for this candidate's scope.
