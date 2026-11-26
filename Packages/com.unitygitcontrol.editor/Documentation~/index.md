# Using Unity Git Control

## Prepare a project

Open a saved project inside a Git working tree. The Unity project can be below the repository root. Track the project's assets and their Unity-generated `.meta` files together, including folder metadata. Keep generated directories such as `Library` and `Temp` out of Git. Use text serialization for scenes and prefabs you want to merge. Configure your Git author identity and authenticate to the desired remote using your normal Git client. Unity uses that existing configuration.

Open **Repository setup** at the top of the Changes window to check Git, the working tree, commit identity, configured remotes and the local LFS installation and checkout filter. The checks run when the window opens. After fixing a setting externally, choose **Recheck setup** or **Refresh** in Pending Changes. Checking the remote looks only at local configuration. Use **Fetch** or **File Locks → Refresh** to check the server.

For a new project, initialize Git in the intended repository root. For an existing project, open its checked-out clone. From inside the repository, set your identity with `git config --local user.name "Your Name"` and `git config --local user.email "you@example.com"`. Git can also inherit these values or resolve separate author and committer identities. The panel explains which field needs attention without displaying personal values. Staging works without a commit identity. Commit review and confirmation each check that Git can resolve both identities.

For large binary assets, set up LFS in the repository before adding the files. For example, `git lfs track "*.fbx"` writes an attribute rule. Review and commit `.gitattributes` with the assets it affects. Check an individual asset with `git check-attr filter lockable -- "Assets/Model.fbx"`. Existing tracked binaries may need a separate conversion. A lockable rule, LFS storage and a server lock are three separate steps.

## Review and share an edit

**Pending Changes** groups an asset and its metadata and keeps each member's index and working-file status visible. Selecting a partially staged group for staging can replace the staged version with the saved working file. Review the affected paths before applying. Unstage returns the reviewed entries to their HEAD versions in the index and preserves the files on disk. A commit requires an attached branch, a message and confirmation of any staged paths outside the selection. After an external edit or hook changes the reviewed state, start a fresh review. Text previews display up to 64,000 characters.

Project badges use `*` for working changes, `S` for staged changes, `S*` for both and `!` for a conflict. Open the Changes window to keep the cache active, or choose **Unity Git Control** in the project's version control settings to keep badges active with the window closed.

**Incoming / Outgoing** compares HEAD to local remote-tracking refs. Choose the configured upstream or inspect a named remote and branch. **Fetch** updates the comparison from the server. **Push** sends the local commit to the inspected branch. If a push is rejected or its result is uncertain, fetch and inspect the remote tip before retrying. **Pull** requires a clean index and working tree and a fast-forward. Reconcile diverged histories with Git.

**History** displays commits, filters and per-file changes. Select a Project asset to inspect its history or its metadata history. Merge commit diffs use the first parent. **Branches** shows local and remote-tracking refs. Switch to an existing local branch after fetching any required LFS objects. Save unsaved assets and scenes, exit Prefab Mode and close any open scene the checkout would replace. Pending Changes lists saved files on disk. If checkout reports unsaved Editor changes, inspect the named asset or Project Settings page, save the edits you intend to keep in Unity, then refresh Pending Changes before retrying. An in-memory dirty flag on an imported shader alone can be ignored when checkout leaves its source and metadata untouched. A slow local checkout can briefly hold Editor input while Unity protects those files.

## Compare a file in an external viewer

In **Edit → Preferences → Unity Git Control**, choose **Configured Git tool (diff.tool)**, **Visual Studio Code**, **WinMerge** or **Beyond Compare**. This is a per-user Unity preference. You can also open it with **Viewer…** next to the external diff button. Install the viewer so Git for Windows can launch it. Run `git difftool --tool-help` to check which tools Git can find. With the configured-tool option, set `diff.tool` to your preferred Git tool name, for example `git config --local diff.tool vscode`. A custom Git tool should open the two inputs supplied as `$LOCAL` and `$REMOTE` and wait until its comparison closes. [Git difftool](https://git-scm.com/docs/git-difftool)

- In **Pending Changes**, start a **Stage…**, **Unstage…** or **Commit…** review, select a path under **Compare file**, and click **Open external diff**. For a staged and unstaged mix, Stage shows the index and proposed staged version. Unstage shows the index and proposed restored version. Commit compares HEAD with the reviewed index. The asset and its `.meta` can be opened individually.
- In **History**, inspect a commit, select a changed path and click **Open external diff**. This uses the inspected commit and its first parent. A root commit compares against an empty tree.

The viewer receives the Git revisions captured for that comparison. You can continue using Unity while it is open. To commit, return to Pending Changes and confirm the review there. For a binary or LFS asset, use its metadata when you want to compare importer settings.

## Work with a locked asset

1. Select a tracked LFS asset in the Project window. In **File Locks**, select its remote and refresh ownership. If it needs a lockable rule, review **This file…** or **All files of this type…**, apply the rule and share the reviewed `.gitattributes` change with the team.
2. Acquire the lock before editing. This sends a request to the selected remote's LFS service. Another user can refresh locks from their own clone to see the owner. The badges are `L` for your lock and `L*` for another owner's lock.
3. Commit and share the change, then refresh and release your own lock when the path is clean. If verification fails or expires, refresh to check ownership before acting. Host support, permissions and credentials determine the result.

## Resolve a conflict

In **Pending Changes**, select the conflicted group and its specific path. **Inspect / preview merge** uses the active Editor installation's UnityYAMLMerge for a text scene or prefab with suitable base, ours and theirs revisions. Review the proposed contents before choosing **Replace file and stage merge**. Inspect the result in Unity. For binary files, missing stages or overlapping edits that the tool cannot resolve, resolve with your Git tools and refresh Changes. Finish the in-progress Git operation externally.

## Tested environments

| Environment | Evidence |
| --- | --- |
| Windows, Unity 6000.3.10f1, Git 2.48.1.windows.1, Git LFS 3.6.1 | Development host for local Git collaboration, checkout safety, lock failures, merge review and package regressions. |
| Azure Repos over HTTPS | Two authenticated identities exchanged an LFS FBX and its metadata and verified lock acquisition, contention, ownership and release using Unity 6000.6.0f1. |
| GitHub and GitLab | The same Git and LFS commands apply. Hosted transfer and two-identity lock verification are pending. |

The package targets the Windows Editor. Other Editor platforms, SSH hosting workflows and additional LFS client versions await verification.
