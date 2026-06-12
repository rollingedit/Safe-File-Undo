using SafeOps.Core;

namespace SafeOps.Core.Tests;

public sealed class ExactnessStateTests
{
    [Fact]
    public void Available_HasNoReasonAndAvailableUndoStatus()
    {
        ExactnessState state = ExactnessState.Available();

        Assert.True(state.ExactUndoAvailable);
        Assert.Equal(UndoStatus.Available, state.UndoStatus);
        Assert.Null(state.Reason);
    }

    [Fact]
    public void Unavailable_RequiresExactReason()
    {
        Assert.Throws<ArgumentException>(() => ExactnessState.Unavailable(UndoStatus.Blocked, " "));
    }

    [Fact]
    public void Unavailable_CannotUseAvailableStatus()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ExactnessState.Unavailable(UndoStatus.Available, "No reason."));
    }
}
