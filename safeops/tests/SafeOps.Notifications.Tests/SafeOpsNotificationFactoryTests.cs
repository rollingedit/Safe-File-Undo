using SafeOps.Core;
using SafeOps.Notifications;

namespace SafeOps.Notifications.Tests;

public sealed class SafeOpsNotificationFactoryTests
{
    [Fact]
    public void OperationCompleted_WithAvailableUndo_AddsUndoAndViewActions()
    {
        var transaction = NewTransaction(UndoStatus.Available);
        var factory = new SafeOpsNotificationFactory();

        NotificationRequest request = factory.OperationCompleted(transaction);

        Assert.Equal("Safe File Undo operation completed", request.Title);
        Assert.Contains("Undo: Available.", request.Body);
        Assert.Collection(
            request.Actions,
            action =>
            {
                Assert.Equal(NotificationActionKind.Undo, action.Kind);
                Assert.Equal("Undo", action.Label);
                Assert.Equal($"safefileundo://undo/{transaction.Id:D}", action.Arguments);
            },
            action =>
            {
                Assert.Equal(NotificationActionKind.View, action.Kind);
                Assert.Equal("View", action.Label);
                Assert.Equal($"safefileundo://transaction/{transaction.Id:D}", action.Arguments);
            });
    }

    [Theory]
    [InlineData(UndoStatus.Expired)]
    [InlineData(UndoStatus.Invalidated)]
    [InlineData(UndoStatus.Blocked)]
    [InlineData(UndoStatus.Undone)]
    [InlineData(UndoStatus.NonReversible)]
    [InlineData(UndoStatus.UnavailableUnsupported)]
    public void OperationCompleted_WithoutAvailableUndo_AddsViewActionOnly(UndoStatus undoStatus)
    {
        var transaction = NewTransaction(undoStatus);
        var factory = new SafeOpsNotificationFactory();

        NotificationRequest request = factory.OperationCompleted(transaction);

        NotificationAction action = Assert.Single(request.Actions);
        Assert.Equal(NotificationActionKind.View, action.Kind);
        Assert.Equal($"safefileundo://transaction/{transaction.Id:D}", action.Arguments);
    }

    [Fact]
    public void BuildToastXml_WithUndoAndViewActions_UsesProtocolActivation()
    {
        var transaction = NewTransaction(UndoStatus.Available);
        NotificationRequest request = new SafeOpsNotificationFactory().OperationCompleted(transaction);

        string xml = WindowsToastNotificationService.BuildToastXml(request);

        Assert.Contains("activationType=\"protocol\"", xml, StringComparison.Ordinal);
        Assert.Contains($"launch=\"safefileundo://transaction/{transaction.Id:D}\"", xml, StringComparison.Ordinal);
        Assert.Contains($"arguments=\"safefileundo://undo/{transaction.Id:D}\"", xml, StringComparison.Ordinal);
        Assert.Contains($"arguments=\"safefileundo://transaction/{transaction.Id:D}\"", xml, StringComparison.Ordinal);
    }

    private static TransactionRecord NewTransaction(UndoStatus undoStatus)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new TransactionRecord(
            Guid.NewGuid(),
            now,
            now,
            OperationType.Copy,
            TransactionStatus.Completed,
            undoStatus,
            """{"text":"Copy"}""");
    }
}
