namespace SafeOps.Notifications;

public sealed record NotificationRequest(
    string Title,
    string Body,
    IReadOnlyList<NotificationAction> Actions);
