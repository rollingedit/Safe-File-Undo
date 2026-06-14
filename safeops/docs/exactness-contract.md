# Exactness Contract

Safe File Undo must always tell the user exactly what a File Explorer undo will do.

Every Safe File Undo-owned operation must be one of:

- Exact undo available.
- Exact undo unavailable, with an exact reason.
- Blocked before mutation because exact ownership is unavailable.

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

Live Sandbox ownership proof has passed for the tracked operation harness, including slow-click rename followed by Explorer Ctrl+Z. The harness now has a stricter Ctrl+Z dialog contract assertion that must pass in the next live proof before final manual-audit readiness is claimed. Final release still requires user manual audit and push approval.
