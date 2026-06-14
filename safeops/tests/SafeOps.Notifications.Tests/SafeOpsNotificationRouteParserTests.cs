using SafeOps.Notifications;

namespace SafeOps.Notifications.Tests;

public sealed class SafeOpsNotificationRouteParserTests
{
    [Theory]
    [InlineData("undo", NotificationRouteKind.Undo)]
    [InlineData("transaction", NotificationRouteKind.Transaction)]
    public void TryParse_WithSupportedRoute_ReturnsRoute(string host, NotificationRouteKind expectedKind)
    {
        Guid transactionId = Guid.NewGuid();

        bool parsed = SafeOpsNotificationRouteParser.TryParse($"safefileundo://{host}/{transactionId:D}", out NotificationRoute route);

        Assert.True(parsed);
        Assert.Equal(expectedKind, route.Kind);
        Assert.Equal(transactionId, route.TransactionId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://undo/1d7c4c8e-e2d8-420d-956f-b2a6e3e0f0a2")]
    [InlineData("safeops://undo/1d7c4c8e-e2d8-420d-956f-b2a6e3e0f0a2")]
    [InlineData("safefileundo://delete/1d7c4c8e-e2d8-420d-956f-b2a6e3e0f0a2")]
    [InlineData("safefileundo://undo/not-a-guid")]
    public void TryParse_WithUnsupportedRoute_ReturnsFalse(string value)
    {
        bool parsed = SafeOpsNotificationRouteParser.TryParse(value, out NotificationRoute route);

        Assert.False(parsed);
        Assert.Equal(Guid.Empty, route.TransactionId);
    }
}
