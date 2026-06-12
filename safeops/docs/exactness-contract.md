# Exactness Contract

SafeOps must never leave the user guessing what undo will do.

Every operation must be represented as one of:

- Exact undo available.
- Exact undo unavailable, with exact reason.
- Operation deliberately performed without exact undo.

SafeOps does not preview or modify Explorer Ctrl+Z.
