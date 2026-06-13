namespace SafeOps.Notifications;

public sealed record NotificationDeliveryResult(
    bool Delivered,
    string AppUserModelId,
    string ShortcutPath,
    string Message);
