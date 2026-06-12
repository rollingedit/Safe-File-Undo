# Exactness Contract

SafeOps must show the exact undo state before and after each operation.

Every operation must be represented as one of:

- Exact undo available.
- Exact undo unavailable, with exact reason.
- Operation deliberately performed without exact undo.

SafeOps does not preview or modify Explorer Ctrl+Z.

## Implemented Exact Operations

The managed filesystem layer currently implements:

- Safe delete by moving the original file/folder into payload storage and restoring it on undo.
- Safe move and rename with undo blocking when the source path is occupied or the destination changed.
- Safe copy with undo deleting only the created copy.
- Safe copy-overwrite and replace with the overwritten destination preserved in payload storage.

These operations are covered by real temp-directory tests. They are not yet wired to the final Explorer UI or installer.
