# Changelog

To install any public version listed here, copy the Git URL under that version. In Unity, open **Window → Package Management → Package Manager**, choose **+ → Install package from git URL**, and paste it. This also switches an existing install to the chosen version. Commit the updated `Packages/manifest.json` and `Packages/packages-lock.json` to share that revision with your team.

Versions 0.1.0-rc.1 and 0.1.0-rc.2 were private release candidates.

## 0.1.0-rc.5

Unity Git Control can now check for and install new releases from GitHub. If you have an earlier version, install this tag once to enable update notices.

**Install this version**

```text
https://github.com/automat64/unity-git-control.git?path=/Packages/com.unitygitcontrol.editor#v0.1.0-rc.5
```

[GitHub release notes](https://github.com/automat64/unity-git-control/releases/tag/v0.1.0-rc.5)

### Added

- **Changes** now shows available releases for direct Git installs. Choose **Update** to install the new tag, **Release notes** to review it or **Remind me later** to wait a day.
- Use **Window → Unity Git Control → Check for Updates** at any time. Daily GitHub checks can be disabled under **Preferences → Unity Git Control**.

## 0.1.0-rc.4

This release candidate protects staged Unity moves, checks outgoing LFS history and makes checkout and lock operations safer.

**Install this version**

```text
https://github.com/automat64/unity-git-control.git?path=/Packages/com.unitygitcontrol.editor#v0.1.0-rc.4
```

[GitHub release notes](https://github.com/automat64/unity-git-control/releases/tag/v0.1.0-rc.4)

### Fixed

- Reviewing LFS changes no longer leaves temporary hook directories alongside the Git index.
- A refresh or filter that removes a checked row while you have a draft now pauses the commit and keeps your message. **Recheck setup** also updates commit eligibility after an identity change.
- **File Locks** refreshes the available remotes and uses Git’s exact upstream remote. Releasing a lock now checks hidden Git changes and unsaved Unity edits to the locked file.
- **Pull** and branch switching now share Unity project checks. Pull reports changes left by submodules or hooks after a fast-forward. Checkout also protects loaded scenes in local packages at their physical paths.
- **Revert** verifies the SHA-256 digest of restored Git LFS data before replacing any working files, including when a damaged object has the expected size.
- File Locks checks the repository and server again after verifying ownership. If either changes during the request, the operation stops before sending a lock or unlock.
- **Push** now uploads Git LFS objects needed by earlier outgoing commits, even if the latest commit deleted the last LFS asset and the clone has no pre-push hook.
- Git hooks can use wildcard patterns such as `*.cs` again. Previously, hooks could miss matching files and allow a commit or push that should have been blocked.
- **Commit selected** and **Unstage** now require both rows when Git detects only one rename in a staged Unity asset move. This prevents leaving the old asset without its `.meta` or the old `.meta` without its asset.

## 0.1.0-rc.3

First public release candidate. Review and commit Unity assets, sync branches, inspect history and diffs, and manage Git LFS locks from the Editor.

**Install this version**

```text
https://github.com/automat64/unity-git-control.git?path=/Packages/com.unitygitcontrol.editor#v0.1.0-rc.3
```

[GitHub release notes](https://github.com/automat64/unity-git-control/releases/tag/v0.1.0-rc.3)

### Added

- **Commit selected** commits the staged versions of the checked asset groups. Other staged groups stay in the index, and newer working edits stay on disk. Clear the selection to use **Commit all staged**.
- **Revert…** restores a deleted tracked asset and its metadata, or discards selected unstaged edits. The preview lists the paths Git will restore from the index.
- **Delete permanently…** is available when you right-click a new untracked file. You can review the file and its untracked `.meta` before confirming deletion.
- Open file or metadata diffs from Pending Changes and History in VS Code, WinMerge, Beyond Compare, or your configured Git diff tool.

### Changed

- **Stage**, **Unstage**, and **Revert…** now sit above the commit message. Ordinary staging takes one click. Select a staged row to review its asset or metadata diff. The commit message becomes available once files are staged.
- When Unity blocks a pull, branch switch, or reviewed merge, the window lists the affected scenes and assets together.

### Fixed

- You can restore a deleted data asset, such as a terrain material, while an unrelated scene has unsaved edits. Unity imports the restored asset by path.
- An unrelated checkout can proceed when Unity flags an imported shader or a generated font atlas under `Assets/` as dirty. Its importer must be clean, and the checkout must leave the source, its metadata, and its folder metadata untouched. Dirty shaders in editable packages still block checkout.

## 0.1.0-rc.2

- Added **Repository setup** to the Changes window. It checks Git, the working tree, commit identity, remotes, and Git LFS, with instructions for resolving missing settings. Committing rechecks the effective author and committer.

## 0.1.0-rc.1

- Added Pending Changes with repository-wide status, grouped assets and metadata, staging, unstaging, and reviewed local commits.
- Added fetch, push, and clean fast-forward pull, plus commit and asset history, file diffs, and switching between existing local branches.
- Added Git LFS lock ownership checks, lock and release actions, and lockable rules for an individual asset or file type. Added UnityYAMLMerge previews for eligible scene and prefab conflicts.
- Added cancellable read-only comparisons, safeguards for Git writes and checkout, and an EditMode regression suite.
