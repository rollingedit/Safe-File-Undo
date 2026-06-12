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

        Assert.Equal("SafeOps operation completed", request.Title);
        Assert.Contains("Undo: Available.", request.Body);
        Assert.Collection(
            request.Actions,
            action =>
            {
                Assert.Equal(NotificationActionKind.Undo, action.Kind);
                Assert.Equal("Undo", action.Label);
                Assert.Equal($"safeops://undo/{transaction.Id:D}", action.Arguments);
            },
            action =>
            {
                Assert.Equal(NotificationActionKind.View, action.Kind);
                Assert.Equal("View", action.Label);
                Assert.Equal($"safeops://transaction/{transaction.Id:D}", action.Arguments);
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
        Assert.Equal($"safeops://transaction/{transaction.Id:D}", action.Arguments);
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
