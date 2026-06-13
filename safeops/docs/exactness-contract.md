# Exactness Contract

SafeOps must show the exact undo state before and after each operation.

Every operation must be represented as one of:

- Exact undo available.
- Exact undo unavailable, with exact reason.
- Operation deliberately performed without exact undo.

When File Explorer is focused and SafeOps has an owned undo available, Ctrl+Z surfaces that SafeOps undo with exact transaction details before it runs. SafeOps does not inspect Explorer's private native undo stack.

Current blocker: ordinary File Explorer operations are not yet owned by SafeOps. Copy, move, rename, delete, and replace operations started through normal Explorer UI paths must create exact SafeOps transactions before release validation can pass. A seeded SafeOps transaction followed by Explorer-focused Ctrl+Z is not proof of this requirement.

## Implemented Exact Operations

The managed filesystem layer currently implements:

- Safe delete by moving the original file/folder into payload storage and restoring it on undo.
- Safe move and rename with undo blocking when the source path is occupied or the destination changed.
- Safe copy with undo deleting only the created copy.
- Safe copy-overwrite and replace with the overwritten destination preserved in payload storage.
- Folder merge with explicit item planning, payload preservation for overwrites, and reverse-order undo.
- Reparse points, symbolic links, and junctions are rejected for exact mode until explicit link handling is implemented.

These operations are covered by real temp-directory tests, journaled operation tests, CLI smoke commands, desktop UI broker, layout, and notification Undo smoke paths, packaged install validation, live classic Shell verb validation, and Windows Sandbox install/run/uninstall validation. Those checks do not prove ownership of ordinary Explorer operations. Trusted sparse package Explorer validation is optional unless a certificate is supplied.
