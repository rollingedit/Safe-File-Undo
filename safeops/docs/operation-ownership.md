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

Current implemented subpath:

- `SafeOps.ShellExt` now exposes `ICopyHookW` on the existing shell COM object.
- Installer and repair scripts register copy-hook keys under `Directory`, `*`, and `AllFilesystemObjects` so live validation can prove which Explorer file paths actually invoke `ICopyHookW`.
- The hook writes an operation manifest, launches `SafeOps.exe --own-explorer-operation --manifest <path>`, and returns `IDCANCEL` when the handoff succeeds so Explorer does not perform the folder operation.
- `SafeOps.App --self-test-owned-explorer-operation` proves manifest-driven folder copy, move, rename, and delete create SafeOps transactions through the existing runners.

Reason this is not enough:

- Shell copy hooks are an approve/veto extension point for folder operations.
- They do not perform the operation and are not told whether the operation succeeded.
- They do not cover the file-level requirement by themselves.
- Live Explorer validation still needs to prove the registered copy hook cancels Explorer and hands off the folder operation on the real desktop.

Release validation must keep failing until a complete ownership path replaces the pass-through behavior and live Explorer acceptance starts from normal Explorer actions instead of seeded SafeOps transactions.
