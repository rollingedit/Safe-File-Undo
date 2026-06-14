# Exactness Contract

Safe File Undo must never leave the user guessing about a File Explorer undo.

Every Safe File Undo-owned operation must be one of:

- Exact undo available.
- Exact undo unavailable, with an exact reason.
- Blocked before mutation because exact ownership is unavailable.

Explorer filesystem `Ctrl+Z` has a stricter rule: Safe File Undo must always interject. If the next file undo is known because Safe File Undo owned the original operation, Safe File Undo shows a compact `Approve` / `Reject` prompt. If the exact undo is unavailable, Safe File Undo blocks clearly. It must not silently pass through to Explorer native file undo.

Safe File Undo does not inspect, infer, predict, or claim Explorer's private native undo stack. The product requirement is to own the operations before mutation so Safe File Undo knows what Explorer filesystem `Ctrl+Z` would do.

## Required Coverage

The final product must prove exact ownership for normal File Explorer:

- Copy.
- Move.
- Delete.
- Rename.
- Replace/overwrite.
- Folder operations.
- Explorer filesystem `Ctrl+Z` after each supported kind.
- Explorer filesystem `Ctrl+Z` when exact undo is unavailable, proving it blocks clearly.

Seeded transactions are not enough. A valid acceptance test starts with ordinary Explorer user actions and then presses Explorer `Ctrl+Z`.

## Current Status

Not ready for release or user audit.

Manual audit found old installed behavior that opened normal-operation UI and stale rename prompts. Public implementation and validation must be rebuilt against this contract before any artifact is called ready.
