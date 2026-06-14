# Safe File Undo

Safe File Undo is a Windows File Explorer undo-safety layer.

The product goal is strict:

- The user installs one EXE.
- Safe File Undo runs silently in the tray/background.
- The user keeps using File Explorer normally.
- Safe File Undo owns normal Explorer file operations before mutation when it can prove the exact action, source, destination, and affected item.
- Normal copy, cut, paste, move, delete, replace, and rename do not open Safe File Undo windows or confirmation prompts.
- File Explorer filesystem `Ctrl+Z` is the only automatic decision UI.
- Explorer filesystem `Ctrl+Z` must always interject through Safe File Undo. It either shows an exact compact `Approve` / `Reject` undo prompt or blocks clearly when exact undo is unavailable.
- Safe File Undo must not affect `Ctrl+Z` in other apps, text fields, dialogs, terminals, browsers, editors, or non-filesystem Explorer UI.
- Safe File Undo must never guess, inspect Explorer's private native undo stack, or silently fall back to native Explorer file undo.

Current release status: not ready for user audit. The repository is being rebuilt against the strict contract above. Any old flow that opens a main/history/status window, a rename prompt, a progress window, or a normal-operation confirmation during Explorer use is a release blocker.

## Non-Negotiable UX

The final app must behave like this:

1. Install is one EXE and shows clear progress/state.
2. Post-install startup opens no console, no terminal tab, no main window, no history window, and no health popup.
3. Normal Explorer operations are owned silently or blocked clearly before mutation.
4. Explorer filesystem `Ctrl+Z` is always Safe File Undo-owned.
5. The Ctrl+Z prompt is compact, centered over the active Explorer window, and shows:
   - `Undo copy?`, `Undo move?`, `Undo rename?`, `Restore deleted item?`, or `Undo replace?`
   - a short action line
   - the precise file/folder name
   - short tail source/destination/restore paths when relevant
6. Full paths, transaction ids, payload paths, and step logs stay under collapsed Details/Show more.
7. Buttons are `Approve` and `Reject`.
8. UI must not be clipped. Text must fit at Windows desktop scaling used in validation.
9. If Safe File Undo cannot prove the exact undo, it shows a clear unavailable/blocked state. It does not run native Explorer file undo.

## Development Status

Public docs and source are currently being corrected after manual audit found old behavior in installed builds. Do not treat any generated artifact as shippable until the rebuilt installer and real Explorer validation pass.

Known teardown targets:

- Remove old automatic main/history/status UI from production paths.
- Remove old Safe File Undo rename prompt behavior from normal Explorer rename paths.
- Remove normal-operation confirmation prompts.
- Make installer/startup silent after install, with installer progress visible during install.
- Make Ctrl+Z behavior match the strict contract for every Explorer filesystem undo kind.
- Add real tests that fail on old UI, clipped UI, pass-through Explorer filesystem Ctrl+Z, and seeded-only proof.

## Build

Requires .NET SDK `10.0.301` or a compatible .NET 10 feature-band SDK. Build scripts can resolve the user-local SDK through `SAFEOPS_DOTNET_EXE` or `%LOCALAPPDATA%\Microsoft\dotnet10\dotnet.exe`.

Use the repository build wrapper to build the solution and run tests from the workspace root.

Do not run scripts that modify Explorer, shell extension registration, startup, registry, Sandbox, or VM state unless the user explicitly approves that exact validation step.

## Privacy

Safe File Undo is local-only by design: no telemetry, no account, no cloud uploads of file paths, filenames, logs, or file contents.
