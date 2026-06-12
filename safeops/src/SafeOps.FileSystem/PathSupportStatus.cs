namespace SafeOps.FileSystem;

public enum PathSupportStatus
{
    SupportedExact,
    UnsupportedNetworkShare,
    UnsupportedVirtualOrRelativePath,
    UnsupportedMissingPath,
    UnsupportedNonWritablePayloadStore
}
