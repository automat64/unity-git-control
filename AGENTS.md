# Working on Unity Git Control

These instructions apply throughout the repository. The installable Unity Package Manager package lives in `Packages/com.unitygitcontrol.editor/`. Target Unity 6.3 LTS on Windows and use public Unity Editor APIs. Keep package assemblies Editor-only so a consuming project can build a player.

## Where changes belong

| Package directory | Responsibility |
| --- | --- |
| `Editor/Core/` | Repository state, change grouping and operation rules that can run independently of Unity. |
| `Editor/GitCli/` | Git and Git LFS processes, arguments, output parsing and exit handling. |
| `Editor/Integration/` | Repository sessions, main-thread callbacks, asset refreshes and checkout safety. |
| `Editor/Views/` | The dockable window. Render shared snapshots and request operations through the repository session. |
| `Tests/Editor/` | EditMode tests for the package, including Git operations in disposable repositories. |

## Preserve the user's work

- Discover the working tree, remotes and upstreams through Git. Use the user's configured credential helper or SSH setup. Pass paths as literal arguments and parse machine-readable output. Keep credentials and private remote details out of diagnostics and fixtures.
- Keep process I/O and filesystem scans out of repaint callbacks. Run blocking work off the Editor thread where possible, marshal Unity API calls to the main thread, and remove callbacks on reload. Cancelling a task and terminating a Git process are separate events. Account for a write that can finish after cancellation.
- Preserve the index, unstaged edits and Unity GUIDs. Treat the asset and its changed metadata as a group while retaining each path's staged and working state. Preserve Unity-generated `.meta` files when adding or moving package assets.
- Recheck operation preconditions immediately before writing. A changed HEAD or index invalidates a commit review. A selected commit must preserve unrelated staged entries. Check unsaved scenes and assets before overwriting working files. Reconcile repository state after success, failure or interruption.
- Keep stash, reset, clean, force-push, force-unlock and global Git configuration changes out of automatic recovery. Report what completed when a later step fails, including when a local commit succeeds and a push fails.

## Verify a change

1. Open a disposable Unity project on Windows. Install Git for Windows 2.48 or newer and Git LFS for the test suite. In Package Manager, use **Install package from disk** and select the package's `package.json` from your checkout.
2. Install Unity Test Framework in the host project and add `"com.unitygitcontrol.editor"` to the top-level `testables` array in its `Packages/manifest.json`. Preserve existing entries. Run the `UnityGitControl.Editor.Tests` EditMode assembly in Test Runner.
3. For a closed host, the equivalent PowerShell invocation is below. Set the three variables to the installed Unity executable, the test project directory, and a writable XML output path. Check the test count and failures in the result.

```powershell
& $unityEditor -batchmode -nographics -projectPath $testProject -runTests -testPlatform EditMode -assemblyNames UnityGitControl.Editor.Tests -testResults $resultsXml
```

Exercise Git mutations in disposable repositories. Use a second clone for remote workflows and distinct accounts for lock contention. Run hosted tests only against a designated test repository. For checkout or lifecycle changes, exercise the affected path in the Editor with an unsaved asset or scene. For package or assembly changes, verify installation and a Windows player build.

## Open a pull request

Start a short-lived branch from `main`. Describe the user-visible change, how you verified it, and any remaining gaps. For Editor or Git behavior changes, include the Unity patch, Windows and Git versions, and the Git LFS version when relevant. Update the [user guide](Packages/com.unitygitcontrol.editor/Documentation~/index.md) and [changelog](Packages/com.unitygitcontrol.editor/CHANGELOG.md) when behavior changes.

Add user-visible changes under **Unreleased**, creating the heading when needed. In the release PR, move those entries under the version from `package.json`. Give each public release its own copyable Unity Git URL pinned to its `v<version>` tag and link to that version's GitHub Release. Preserve earlier install URLs, including the package subfolder at each tag. Use the same install URL and changelog highlights in the GitHub Release notes.
