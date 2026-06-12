# Installer

The final product must ship as a signed Windows installer or MSIX bundle.

Required installer behavior:

- Register Explorer integration.
- Register startup/status behavior.
- Support clean uninstall.
- Preserve the transaction database during upgrade.
- Avoid replacing binaries during active transactions.

The current repository does not yet include the final installer or signing pipeline.
