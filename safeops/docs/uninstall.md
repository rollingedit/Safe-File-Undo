# Uninstall

Final uninstall behavior must remove Explorer integration and startup registration cleanly.

The developer package includes `tools/uninstall-dev.ps1`, which removes development Explorer registration, removes development startup registration, and deletes the developer install root unless `-KeepFiles` is supplied. The automated packaged install test validates this cleanup in a temporary install root and isolated HKCU registry sandbox.

Restore payload data policy is not finalized in the current managed implementation. The final installer must clearly explain whether restore data is kept, expired, or removed during uninstall.
