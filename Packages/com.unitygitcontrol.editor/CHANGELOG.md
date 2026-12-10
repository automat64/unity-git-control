# Changelog

## Unreleased

- Stage, Unstage and Revert appear together above the commit message and act on the checked groups. Select a staged group to inspect the asset or metadata diff and commit just the checked staged groups. Clear the selection to commit everything staged.
- Right-click a new untracked file in Pending Changes and choose **Delete permanently…** to review and remove it with its untracked metadata.

- Restore a deleted tracked asset and its metadata or discard selected unstaged edits with **Revert…** in Pending Changes. The preview shows the paths and the working-file changes you are about to apply.
- Recover deleted data assets such as terrain materials while unrelated scenes and assets have unsaved edits. Revert checks and imports the restored paths individually.

- Pull, branch switching and reviewed merge application list Editor-memory blockers together. An unrelated checkout can proceed with a dirty imported shader or generated font atlas under `Assets/` when its importer is clean.
- Dirty shaders in embedded and local `file:` packages now block checkout, including when the incoming paths look unrelated. A local package's `Packages/…` path in Unity can differ from its path in Git.
- Open an individual reviewed text file or its metadata in an external diff viewer from Pending Changes or History. Choose your configured Git tool, VS Code, WinMerge or Beyond Compare in Unity Preferences.

## 0.1.0-rc.2

- Review repository setup from the Changes window. See recovery instructions for missing Git, a missing working tree or an incomplete commit identity, plus local checks for remotes and LFS. Commit review rechecks the effective author and committer before applying.

## 0.1.0-rc.1

- Stage, unstage and commit grouped Unity assets and metadata from Pending Changes. Review includes the affected paths across the repository and a bounded text preview.
- Compare local and remote-tracking commits, fetch, push and apply a clean fast-forward pull. Browse commit and asset history, inspect diffs and switch between existing local branches.
- Inspect verified LFS lock ownership, acquire and release locks, and review a lockable rule for one path or an extension. Preview UnityYAMLMerge results for eligible scene and prefab conflicts.
- Keep read-only comparisons interruptible and protect native Git writes, commit review and local checkout. The Editor-only package includes its EditMode regression suite.
