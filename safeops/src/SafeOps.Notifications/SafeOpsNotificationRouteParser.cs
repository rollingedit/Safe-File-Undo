namespace SafeOps.Notifications;

public static class SafeOpsNotificationRouteParser
{
    public static bool TryParse(string value, out NotificationRoute route)
    {
        route = new NotificationRoute(NotificationRouteKind.Transaction, Guid.Empty);

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, "safefileundo", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string host = uri.Host;
        string idText = uri.AbsolutePath.Trim('/');
        if (!Guid.TryParse(idText, out Guid transactionId))
        {
            return false;
        }

        if (string.Equals(host, "undo", StringComparison.OrdinalIgnoreCase))
        {
            route = new NotificationRoute(NotificationRouteKind.Undo, transactionId);
            return true;
        }

        if (string.Equals(host, "transaction", StringComparison.OrdinalIgnoreCase))
        {
            route = new NotificationRoute(NotificationRouteKind.Transaction, transactionId);
            return true;
        }

        return false;
    }
}
