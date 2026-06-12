namespace SafeOps.Notifications;

public sealed record NotificationRoute(
    NotificationRouteKind Kind,
    Guid TransactionId);
