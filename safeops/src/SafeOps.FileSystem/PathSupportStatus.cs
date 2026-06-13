namespace SafeOps.FileSystem;

public enum PathSupportStatus
{
    SupportedExact,
    UnsupportedNetworkShare,
    UnsupportedVirtualOrRelativePath,
    UnsupportedZipVirtualFolder,
    UnsupportedCloudPlaceholder,
    UnsupportedMissingPath,
    UnsupportedReparsePoint,
    UnsupportedNonWritablePayloadStore
}
