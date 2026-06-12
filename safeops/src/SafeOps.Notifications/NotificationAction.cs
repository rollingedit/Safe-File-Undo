namespace SafeOps.Notifications;

public sealed record NotificationAction(
    NotificationActionKind Kind,
    string Label,
    string Arguments);
