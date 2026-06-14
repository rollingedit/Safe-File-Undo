# Installer

User-facing product name: Safe File Undo.

Internal executable and package names are legacy implementation details until the codebase is renamed. They must not appear as product branding in installer UI, prompts, tray text, Start Menu text, or user docs.

## Required Installer UX

- Ship as one EXE.
- Show clear progress/state during install.
- Never leave a blank terminal, blank window, or unexplained hang.
- Do not require the user to install a separate MSIX, certificate, runtime, or ZIP manually.
- After install, start only the silent background/tray process.
- Do not open a main app window, history window, progress window, health popup, or console after install.
- Running the setup EXE over an existing install is a refresh install: stop the old Safe File Undo tray, refresh registrations, remove stale installed files, activate a freshly staged install, preserve user data, and keep progress text moving through those steps.
- A refresh install must not fail halfway with raw `Remove-Item` cleanup output when an old Safe File Undo process was still running.
- The final unsigned/no-paid-signing path must not be blocked on buying a production certificate.

## Current Status

Automated gates passed after the normal-operation blocking fix. User manual audit and push approval are still required.

The current rebuilt artifact is `artifacts\Safe File Undo Setup.exe`. It was validated by gates that execute the setup EXE, verify it is self-contained, verify it has an icon, install to an isolated root, refresh-install over a running old tray with stale installed content, and prove real installed Explorer behavior in Windows Sandbox.

## Validation Rules

Installer validation must prove:

- One EXE launches and shows install progress.
- The child install work runs without visible blank PowerShell or terminal windows.
- Setup refresh install stops the previous tray process and removes stale installed app content before activating the new build.
- Startup registration launches only the silent background/tray executable.
- No main/status/history window appears after install.
- Normal Explorer operations do not show Safe File Undo UI and are not swallowed or hard-blocked by Safe File Undo.
- Explorer filesystem `Ctrl+Z` shows the compact `Approve` / `Reject` prompt only for an exact owned undo, silently no-ops only when Safe File Undo has no tracked undo and Explorer's undo signal is inactive, treats active Explorer undo with no exact Safe File Undo record as a tracking miss, and never shows a generic unknown/unavailable prompt.

Do not run installer, shell registration, registry repair, Explorer restart, Windows Sandbox, or VM validation on the user's active machine without explicit approval for that exact step.
