# Supported Filesystems

## Current Managed Support

The current managed implementation supports fully qualified local filesystem paths that exist at preflight time.

Network share paths are rejected for exact undo because SafeOps cannot guarantee a local payload store it controls.

Relative, missing, virtual, ZIP-folder, network-share, and offline cloud-placeholder paths are rejected for exact undo.

## Implemented Local Support

- Local NTFS/ReFS files and folders.
- Long paths.
- Unicode paths.
- Hidden and read-only files when permissions allow.

## Blocks

- Network shares unless explicitly run without exact undo.
- MTP/PTP devices.
- ZIP folders and virtual shell folders.
- Reparse points, symbolic links, and junctions until explicit link-identity handling is implemented.
- Unavailable cloud placeholders unless hydration is implemented.
- Locations where SafeOps cannot create controlled restore storage.

Offline cloud placeholders must be made available locally before SafeOps can create exact undo data.
