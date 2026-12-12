# Using Unity Git Control

## Prepare a project

Open a saved project inside a Git working tree. The Unity project can be below the repository root. Track the project's assets and their Unity-generated `.meta` files together, including folder metadata. Keep generated directories such as `Library` and `Temp` out of Git. Use text serialization for scenes and prefabs you want to merge. Configure your Git author identity and authenticate to the desired remote using your normal Git client. Unity uses that existing configuration.

Open **Repository setup** at the top of the Changes window to check Git, the working tree, commit identity, configured remotes and the local LFS installation and checkout filter. The checks run when the window opens. After fixing a setting externally, choose **Recheck setup** or **Refresh** in Pending Changes. Checking the remote looks only at local configuration. Use **Fetch** or **File Locks → Refresh** to check the server.

For a new project, initialize Git in the intended repository root. For an existing project, open its checked-out clone. From inside the repository, set your identity with `git config --local user.name "Your Name"` and `git config --local user.email "you@example.com"`. Git can also inherit these values or resolve separate author and committer identities. The panel explains which field needs attention without displaying personal values. Staging works without a commit identity. Committing checks that Git can resolve both identities.

For large binary assets, set up LFS in the repository before adding the files. For example, `git lfs track "*.fbx"` writes an attribute rule. Review and commit `.gitattributes` with the assets it affects. Check an individual asset with `git check-attr filter lockable -- "Assets/Model.fbx"`. Existing tracked binaries may need a separate conversion. A lockable rule, LFS storage and a server lock are three separate steps.

## Check for updates

Starting with 0.1.0-rc.5, the **Changes** window checks the public GitHub release list in the background once every 24 hours while open. Use **Window → Unity Git Control → Check for Updates** to check immediately. The notice appears in **Changes**. Release candidates can update to newer candidates or stable releases. Stable installations only offer newer stable releases.

Choose **Release notes** to review the changes or **Remind me later** to hide the notice for a day. **Update** asks Unity Package Manager to install the selected Git tag. Finish any Git operation and copy or finish an open commit draft before updating because Unity can reload scripts. Review and commit the updated `Packages/manifest.json` and `Packages/packages-lock.json` to share the update.

The checker supports direct installs from this repository's HTTPS Git URL with the package subfolder and either a matching release tag or no revision. Updating an unpinned install pins it to the offered tag. Local, embedded, registry, indirect, fork, branch and commit-specific installs keep their existing update workflow. For versions before 0.1.0-rc.5, install a newer URL from the [changelog](../CHANGELOG.md) once to get the checker.

Turn off **Check GitHub for package updates once a day** in **Edit → Preferences → Unity Git Control** to use manual checks only. Automatic checks skip batch mode and stay quiet when offline. Checks use the public GitHub API without your Git credentials or project data. The check time and offered version are cached in your Editor preferences.

## Review and share an edit

In **Pending Changes**, check the asset groups in the list, then click **Stage** or **Unstage** above the commit message. An asset and its changed `.meta` share a row. If a file has both staged and unstaged edits, review the paths before changing its staged version. Unstage keeps the working files on disk.

If you move an asset and edit it or its `.meta`, Git may recognize only one of the two renames. **Pending Changes** then shows the new path and a separate deletion at the old path. Check both rows before using **Commit selected** or **Unstage**. If you check only one, the window names both paths. Clear any filters to find the other row.

Select a staged row to see its diff against HEAD. Use the file picker to inspect the asset or its metadata. When you select several groups, choose a file to preview. Text previews display up to 64,000 characters.

If a checked row disappears while you have a draft, the commit button stays disabled and your message is preserved. Select the intended files again. To include all staged files, select a row and then deliberately clear the selection. After updating your Git identity, choose **Recheck setup** to update the commit button without changing the selection.

Staging a file enables the commit message. **Commit selected (N)** commits the staged versions of the checked groups. Other staged groups stay in the index, and newer working edits stay on disk. Clear the selection to use **Commit all staged (N)**, which includes staged groups hidden by a filter. The button count is in asset groups. A changed index or HEAD requires a fresh review. For a submodule, stage its commit reference using Git. Either commit action can include that staged reference while preserving the submodule checkout.

Git hooks can use their usual file patterns. For example, a pre-commit hook that runs `git diff --cached --name-only -- '*.cs'` sees the staged scripts included in the proposed commit. **Commit selected** leaves other staged scripts out of that check. File selections in the window still match exact names, including brackets in names such as `File[1].cs`.

When **Stage** or **Revert** previews an LFS asset, the package isolates its temporary index from your repository hooks. It prevents Git LFS from creating temporary hook directories during the preview. Existing hook directories are left intact.

Project badges use `*` for working changes, `S` for staged changes, `S*` for both and `!` for a conflict. Open the Changes window to keep the cache active, or choose **Unity Git Control** in the project's version control settings to keep badges active with the window closed.

To recover a deleted tracked asset, right-click its row in **Pending Changes** and choose **Revert…**. Check the asset and its `.meta` in the preview, then choose **Revert reviewed paths**. Unity reimports the restored asset with the GUID from its metadata. You can also check multiple groups and use **Revert…** beside **Unstage**. Revert discards unstaged edits to the listed files and restores the versions currently staged in Git. For a staged deletion, **Unstage** the group first. For a moved asset, resolve the move if Unity reports that another path uses the GUID.

For LFS assets, **Revert** checks the restored bytes against the SHA-256 recorded in the staged pointer before it replaces any file. If the check fails, the working asset and its metadata stay untouched. Check the local LFS cache and fetch a valid copy before retrying.

To discard a new untracked file, right-click its row and choose **Delete permanently…**. Check the listed paths, then choose **Delete permanently** or **Cancel**. For a new Unity script, this removes the script and its untracked `.meta` together. Git has no staged copy to restore. Unity checks for unsaved scenes and assets before refreshing the project. Deleting a script can also trigger recompilation.

You can restore a deleted material under `Assets/` while another scene or terrain asset has unsaved edits. Unity imports the restored material by path. The same applies to selections consisting entirely of missing supported data files, including scenes, prefabs, textures and FBX models. A loaded scene or an unsaved asset at a selected path still blocks Revert. Reverting an existing modified file, metadata on its own, scripts or project settings uses the full checkout checks.

If you deleted an entire folder, restore the folder's tracked contents and its own `.meta` together using Git. This also preserves the folder GUID. A file that was never staged or committed has no copy in Git to restore.

**Incoming / Outgoing** compares HEAD to local remote-tracking refs. Choose the configured upstream or inspect a named remote and branch. **Fetch** updates the comparison from the server. **Push** sends the local commit to the inspected branch. If a push is rejected or its result is uncertain, fetch and inspect the remote tip before retrying. **Pull** requires a clean index and working tree and a fast-forward. Reconcile diverged histories with Git.

Before updating the remote branch, **Push** asks Git LFS to upload objects from the outgoing history. This includes assets deleted in later commits. If the upload fails, your local commits remain available. Check the LFS installation, remote access and missing objects before retrying.

**History** displays commits, filters and per-file changes. Select a Project asset to inspect its history or its metadata history. Merge commit diffs use the first parent. **Branches** shows local and remote-tracking refs. Switch to an existing local branch after fetching any required LFS objects. A slow local checkout can briefly hold Editor input while Unity protects those files.

### When Unity blocks a checkout

Pull, Revert, branch switching and applying a reviewed merge list the scenes and assets that need attention together. Each asset has a path and Unity object type. Pending Changes shows files saved on disk. A material, importer or project setting can still have edits in memory.

Save edits you want to keep, exit Prefab Mode and close any open scene the checkout would replace. For `ProjectSettings/QualitySettings.asset`, inspect **Edit → Project Settings → Quality**. Review any saved differences in Pending Changes before retrying.

**Pull** and branch switching require the destination to contain `Packages/manifest.json` and `ProjectSettings/ProjectVersion.txt`. If the Unity version file changes, close the Editor and update the project with Git. Resolve any `skip-worktree` or `assume-unchanged` flags before checkout so Git can see local edits. A blocked pull can still update the remote-tracking branch during Fetch.

After a fast-forward, check **Pending Changes** if Unity reports remaining files. The branch has advanced. A hook may have edited a file, or a submodule may still be on its previous commit. Review its local work before updating the submodule separately. For a scene in a local package, close the scene if Git will change its source, its `.meta` or a parent folder’s `.meta`.

Unity can mark an imported shader or a font's generated texture atlas dirty even when the source is unchanged. Under `Assets/`, these flags alone allow checkout when the importer is clean and the incoming files leave the source, its metadata and its folder metadata untouched. Editable font assets, standalone textures and importer settings remain protected.

For TextMesh Pro, check the filename shown beside `Texture2D`. For example, `LiberationSans.ttf` owns a texture generated by the font importer. `LiberationSans SDF.asset` owns a separately saved atlas. A warning on the latter can indicate an edit to the TMP font itself, even if Git still shows a clean worktree.

Dirty shaders in editable packages also require attention. This includes embedded packages and local `file:` dependencies. Unity can display an editable file under `Packages/` even when its source lives elsewhere in the Git worktree.

If a flag persists after **Save Project** and Git shows no changes, the blocker list identifies the object for a bug report. To finish an upstream pull on the installed version, save any work you intend to keep, close Unity and address any save prompts. Once the Editor has exited, run `git status` in the clone. If the tree is clean and the intended upstream is configured, run `git pull --ff-only` and reopen the project.

## Compare a file in an external viewer

In **Edit → Preferences → Unity Git Control**, choose **Configured Git tool (diff.tool)**, **Visual Studio Code**, **WinMerge** or **Beyond Compare**. This is a per-user Unity preference. You can also open it with **Viewer…** next to the external diff button. Install the viewer so Git for Windows can launch it. Run `git difftool --tool-help` to check which tools Git can find. With the configured-tool option, set `diff.tool` to your preferred Git tool name, for example `git config --local diff.tool vscode`. A custom Git tool should open the two inputs supplied as `$LOCAL` and `$REMOTE` and wait until its comparison closes. [Git difftool](https://git-scm.com/docs/git-difftool)

- In **Pending Changes**, select a staged row, choose a path under **Staged diff**, and click **Open external diff**. To compare a working file with its indexed version before staging, right-click the row and choose **Review working changes…**. Revert shows the working version and the indexed version that will replace it.
- In **History**, inspect a commit, select a changed path and click **Open external diff**. This uses the inspected commit and its first parent. A root commit compares against an empty tree.

The viewer receives the Git revisions captured for that comparison. You can continue using Unity while it is open. For a binary or LFS asset, use its metadata when you want to compare importer settings.

## Work with a locked asset

1. Select a tracked LFS asset in the Project window. In **File Locks**, select its remote and refresh ownership. If it needs a lockable rule, review **This file…** or **All files of this type…**, apply the rule and share the reviewed `.gitattributes` change with the team.
2. Acquire the lock before editing. This sends a request to the selected remote's LFS service. Another user can refresh locks from their own clone to see the owner. The badges are `L` for your lock and `L*` for another owner's lock.
3. Commit and share the change, then refresh and release your own lock when the path is clean. If verification fails or expires, refresh to check ownership before acting. Host support, permissions and credentials determine the result.

**Refresh locks** reloads the remote list. The initial selection follows Git’s configured upstream remote when available. If your chosen remote disappears, select its replacement and refresh to verify ownership again.

Before release, save and commit edits to the locked scene, asset or importer. If Git hides the file with `skip-worktree` or `assume-unchanged`, review the flag and local contents with Git. Unrelated unsaved Unity edits can stay open.

Use a remote with a single push URL for **File Locks**. If the branch, commit or LFS server changes during verification, refresh ownership on the intended remote before trying again.

## Resolve a conflict

In **Pending Changes**, select the conflicted group and its specific path. **Inspect / preview merge** uses the active Editor installation's UnityYAMLMerge for a text scene or prefab with suitable base, ours and theirs revisions. Review the proposed contents before choosing **Replace file and stage merge**. Inspect the result in Unity. For binary files, missing stages or overlapping edits that the tool cannot resolve, resolve with your Git tools and refresh Changes. Finish the in-progress Git operation externally.

## Tested environments

| Environment | Evidence |
| --- | --- |
| Windows 11 Pro, Unity 6000.6.9f1, Git 2.48.1.windows.1, Git LFS 3.6.1 | Release candidates 0.1.0-rc.4 and 0.1.0-rc.5. Checks include local LFS transfers, a local lock service and a GitHub release update through Package Manager. |
| Windows, Unity 6000.3.10f1, Git 2.48.1.windows.1, Git LFS 3.6.1 | Development host for local Git collaboration, checkout safety, lock failures, merge review and package regressions. |
| Azure Repos over HTTPS | Two authenticated identities exchanged an LFS FBX and its metadata and verified lock acquisition, contention, ownership and release using Unity 6000.6.0f1. |
| GitHub and GitLab | The same Git and LFS commands apply. Hosted transfer and two-identity lock verification are pending. |

The package targets the Windows Editor. Other Editor platforms, SSH hosting workflows and additional LFS client versions await verification.
