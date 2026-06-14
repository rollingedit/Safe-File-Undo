# Safe File Undo

Safe File Undo is a Windows File Explorer undo-safety layer.

The product goal is strict:

- The user installs one EXE.
- Safe File Undo runs silently in the tray/background.
- The user keeps using File Explorer normally.
- Safe File Undo must know normal Explorer file operations before `Ctrl+Z` can undo them, with exact action, source, destination, and affected item.
- Normal copy, cut, paste, move, delete, replace, and rename do not open Safe File Undo windows or confirmation prompts.
- Normal Explorer operations must not be hard-blocked or swallowed by Safe File Undo. A missed operation is a release blocker, not a user-facing OK popup or a silent lost action.
- File Explorer filesystem `Ctrl+Z` is the only automatic decision UI.
- Explorer filesystem `Ctrl+Z` is owned by Safe File Undo. It uses Safe File Undo's exact tracked stack for operation truth and a non-mutating Explorer undo-availability signal only for activation/no-op decisions. Exact tracked undo shows a compact `Approve` / `Reject` prompt; empty tracked stack plus inactive Explorer undo signal silently does nothing; active Explorer undo signal with no exact tracked operation is a tracking miss/release blocker. It never falls through to native Explorer file undo.
- Safe File Undo must not affect `Ctrl+Z` in other apps, text fields, dialogs, terminals, browsers, editors, or non-filesystem Explorer UI.
- Safe File Undo must never derive undo details from Explorer's private native undo stack or silently fall back to native Explorer file undo.

Current release status: not ready. A manual audit found forbidden old normal-operation blocking behavior in an installed build. Source is being corrected and must be rebuilt and re-audited before release.

## Non-Negotiable UX

The final app must behave like this:

1. Install is one EXE and shows clear progress/state.
2. Post-install startup opens no console, no terminal tab, no main window, no history window, and no health popup.
3. Normal Explorer operations are tracked silently and must never be blocked by an OK popup, swallowed input, main window, history window, or confirmation prompt.
4. Explorer filesystem `Ctrl+Z` is always Safe File Undo-owned.
5. The Ctrl+Z prompt is compact, centered over the active Explorer window, and shows:
   - `Undo copy?`, `Undo move?`, `Undo rename?`, `Restore deleted item?`, or `Undo replace?`
   - a short action line
   - the precise file/folder name
   - short tail source/destination/restore paths when relevant
6. Full paths, transaction ids, payload paths, and step logs stay under collapsed Details/Show more.
7. Buttons are `Approve` and `Reject`.
8. UI must not be clipped. Text must fit at Windows desktop scaling used in validation.
9. If the tracked Safe File Undo stack has no file operation to undo and Explorer's undo signal is inactive, `Ctrl+Z` does nothing silently. If Explorer's undo signal is active but Safe File Undo has no exact tracked operation, that is noncompliant and must be fixed before release. It does not run native Explorer file undo.

## Development Status

Public docs and source are being corrected after manual audit found old blocking behavior in installed builds. Do not treat older Sandbox proof as release readiness until the rebuilt installer passes manual audit of normal Explorer actions and Ctrl+Z prompts.

Remaining release blockers:

- User manual audit of the rebuilt one-EXE installer and installed File Explorer behavior.
- Push only after explicit approval.

## Build

Requires .NET SDK `10.0.301` or a compatible .NET 10 feature-band SDK. Build scripts can resolve the user-local SDK through `SAFEOPS_DOTNET_EXE` or `%LOCALAPPDATA%\Microsoft\dotnet10\dotnet.exe`.

Use the repository build wrapper to build the solution and run tests from the workspace root.

Do not run scripts that modify Explorer, shell extension registration, startup, registry, Sandbox, or VM state unless the user explicitly approves that exact validation step.

## Privacy

Safe File Undo is local-only by design: no telemetry, no account, no cloud uploads of file paths, filenames, logs, or file contents.
