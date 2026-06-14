# Exactness Contract

Safe File Undo must always tell the user exactly what a File Explorer undo will do.

Every Safe File Undo-owned operation must be one of:

- Exact undo available.
- Exact tracking miss found during validation and treated as a release blocker.

Normal Explorer operations must not be replaced by a Safe File Undo OK popup, swallowed input, main window, or confirmation prompt. The user keeps using Explorer normally; Safe File Undo's automatic decision UI appears only at Explorer filesystem `Ctrl+Z`.

Explorer filesystem `Ctrl+Z` has a stricter rule. If the next file undo is known because Safe File Undo owned the original operation, Safe File Undo shows a compact `Approve` / `Reject` prompt. If Safe File Undo has no tracked file operation and Explorer's undo signal is inactive, Safe File Undo does nothing and shows no UI. If Explorer says a file undo is active but Safe File Undo has no exact tracked operation, that is a tracking miss and release blocker. Safe File Undo must not silently pass through to Explorer native file undo.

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
- Explorer filesystem `Ctrl+Z` when no file undo is active, proving it does not false-trigger.
- Explorer filesystem `Ctrl+Z` when Explorer has an active undo but Safe File Undo has no tracked operation, proving native Explorer undo is blocked and the build is treated as noncompliant.

Seeded transactions are not enough. A valid acceptance test starts with ordinary Explorer user actions and then presses Explorer `Ctrl+Z`.

## Current Status

Automated gates passed after the normal-operation blocking fix, including consolidated Windows Sandbox live Explorer validation. User manual audit and push approval are still required.
