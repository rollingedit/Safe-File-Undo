# Native Explorer Operation Ownership

Current status: blocked.

The existing Ctrl+Z prompt path is useful only after SafeOps already owns a transaction. The missing product layer is ownership of ordinary Explorer operations before they complete.

Required live coverage:

- Ordinary Explorer copy creates an exact SafeOps transaction.
- Ordinary Explorer move creates an exact SafeOps transaction.
- Ordinary Explorer rename creates an exact SafeOps transaction.
- Ordinary Explorer delete creates an exact SafeOps transaction.
- Ordinary Explorer replace or overwrite creates an exact SafeOps transaction.
- Explorer-focused Ctrl+Z shows the exact action and affected file/folder names for that transaction.

Current scaffold:

- `SafeOps.ShellExt` now exposes `ICopyHookW` on the existing shell COM object.
- Installer and repair scripts register `HKCU\Software\Classes\Directory\shellex\CopyHookHandlers\SafeOps`.
- The hook currently returns `IDYES` and does not collect paths, block operations, or launch SafeOps.

Reason this is not enough:

- Shell copy hooks are an approve/veto extension point for folder operations.
- They do not perform the operation and are not told whether the operation succeeded.
- They do not cover the whole file-level requirement by themselves.

Release validation must keep failing until a complete ownership path replaces the pass-through behavior and live Explorer acceptance starts from normal Explorer actions instead of seeded SafeOps transactions.
