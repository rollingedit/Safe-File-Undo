# Native Explorer Operation Ownership

Current status: not ready; manual installed audit found a Ctrl+Z tracking miss after Explorer copy/paste.

Safe File Undo must own ordinary File Explorer operations before they mutate files. It cannot depend on seeded transactions, Explorer's private native undo stack, or after-the-fact guessing.

The owned-input bridge is being rebuilt around exact tracking plus an Explorer undo-active activation signal. Final readiness requires a rebuilt package and isolated real Explorer run proving the full harness from the installed/package layout.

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
- Explorer filesystem `Ctrl+Z` silently does nothing when the tracked Safe File Undo stack has no file operation to undo.
- `Ctrl+Z` outside Explorer filesystem context is not affected.

## Noncompliant Behavior

These are release blockers:

- Normal Explorer operations open a main window, history window, status window, progress window, rename prompt, or confirmation prompt.
- Explorer filesystem `Ctrl+Z` falls through to native Explorer file undo.
- Explorer filesystem `Ctrl+Z` shows a generic unknown/unavailable popup when the tracked Safe File Undo stack is empty.
- A prompt uses vague language, long raw paths, transaction ids, payload paths, or step logs in the primary view.
- A test passes by creating a transaction directly instead of starting from a real Explorer operation.

## Implementation Rule

If exact source, destination, operation kind, and affected item cannot be proven before mutation, the operation must be blocked before mutation. For Explorer filesystem `Ctrl+Z`, Safe File Undo uses its tracked operation stack: exact tracked undo shows the approval prompt; empty tracked stack silently no-ops; native Explorer file undo is never allowed through.
