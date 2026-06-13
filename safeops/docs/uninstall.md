# Uninstall

Uninstall behavior must remove Explorer integration, protocol registration, startup registration, and Start Menu shortcuts cleanly.

The developer package includes `tools/uninstall-dev.ps1`, which removes development Explorer registration, protocol registration, startup registration, and the developer install root unless `-KeepFiles` is supplied.

The release-named installer fallback includes `tools/uninstall.ps1`, which removes the per-user Explorer integration, protocol registration, startup registration, Start Menu shortcut, installed AppX sparse package identity when present, and install root. The automated packaged install test validates cleanup in a temporary install root and isolated HKCU registry sandbox.

Transaction databases and payload data live outside the app install root by default. Uninstall scripts remove the app integration and binaries, but do not remove external transaction data roots unless `-RemoveData` is passed. The release-shaped packaged install test verifies upgrade preserves transaction and payload sentinels, default uninstall preserves them, and `-RemoveData` removes the selected data root.
