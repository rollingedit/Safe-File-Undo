namespace SafeOps.Desktop;

public sealed record AffectedItemPreview(
    string Name,
    string? ParentPath,
    string ItemKind);

public sealed record ObservedPathPair(
    string SourcePath,
    string DestinationPath);

public sealed record ObservedDeletePayload(
    string OriginalPath,
    string PayloadPath);

public sealed record OwnedUndoPreview(
    Guid TransactionId,
    string Operation,
    string Summary,
    string Message,
    string Title,
    string Action,
    string Item,
    string? FromPath,
    string? ToPath,
    string Details,
    IReadOnlyList<AffectedItemPreview> AffectedItems);
