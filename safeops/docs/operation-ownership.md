# Native Explorer Operation Ownership

Current status: not ready. Manual audit found forbidden old normal-operation blocking behavior in an installed build. Source must be corrected, rebuilt, and re-audited before release.

Safe File Undo must know ordinary File Explorer operations before Explorer `Ctrl+Z` can undo them. It cannot depend on seeded transactions, Explorer's private native undo stack, after-the-fact reconstruction, or a user-facing blocker as a substitute for exact tracking.

The owned-input bridge is built around exact tracking plus an Explorer undo-active activation signal. Explorer's signal is only used to decide activation/no-op; it is never used for operation details.

## Required Live Coverage

Release validation must prove ordinary Explorer user actions:

- Copy creates an exact Safe File Undo transaction.
- Move creates an exact Safe File Undo transaction.
- Delete creates an exact Safe File Undo transaction.
- Rename creates an exact Safe File Undo transaction without showing a normal-operation rename prompt.
- Replace or overwrite creates an exact Safe File Undo transaction.
- Folder operations create exact Safe File Undo transactions.
- Explorer filesystem `Ctrl+Z` is intercepted by Safe File Undo.
- Explorer filesystem `Ctrl+Z` shows compact `Approve` / `Reject` only when an exact tracked undo exists.
- Explorer filesystem `Ctrl+Z` silently does nothing only when the tracked Safe File Undo stack has no file operation to undo and Explorer's undo signal is inactive.
- Explorer filesystem `Ctrl+Z` treats an active Explorer undo signal without an exact tracked Safe File Undo operation as a tracking miss and release blocker.
- `Ctrl+Z` outside Explorer filesystem context is not affected.

## Noncompliant Behavior

These are release blockers:

- Normal Explorer operations open a main window, history window, status window, progress window, rename prompt, or confirmation prompt.
- Normal Explorer operations show an OK-only Safe File Undo popup.
- Safe File Undo swallows or hard-blocks normal Explorer copy, cut, paste, move, delete, replace, drag/drop, context-menu, command-bar, or rename input.
- Explorer filesystem `Ctrl+Z` falls through to native Explorer file undo.
- Explorer filesystem `Ctrl+Z` shows a generic unknown/unavailable popup.
- Explorer says a file undo is active but Safe File Undo has no exact tracked operation for it.
- A prompt uses vague language, long raw paths, transaction ids, payload paths, or step logs in the primary view.
- A test passes by creating a transaction directly instead of starting from a real Explorer operation.

## Implementation Rule

If exact source, destination, operation kind, and affected item cannot be known for a normal Explorer operation, that is a release blocker to fix. It is not acceptable to replace tracking with an OK popup, a swallowed action, a main window, or an unknown operation state. For Explorer filesystem `Ctrl+Z`, Safe File Undo uses its tracked operation stack plus the Explorer undo-active signal: exact tracked undo shows the approval prompt; empty tracked stack plus inactive Explorer undo signal silently no-ops; active Explorer undo signal without a tracked operation is a tracking miss and release blocker. Native Explorer file undo is never allowed through.
