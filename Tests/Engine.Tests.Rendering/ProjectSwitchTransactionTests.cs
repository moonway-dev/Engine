using Engine.Editor;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class ProjectSwitchTransactionTests
{
    [Fact]
    public void SuccessKeepsChangesAndDoesNotRunRollback()
    {
        List<string> calls = [];
        ProjectSwitchTransaction? retained = null;
        ProjectSwitchTransaction.Run(transaction =>
        {
            retained = transaction;
            transaction.Step(() => calls.Add("apply A"), () => calls.Add("rollback A"));
            transaction.Step(() => calls.Add("apply B"), () => calls.Add("rollback B"));
        });
        Assert.Equal(new[] { "apply A", "apply B" }, calls);
        Assert.Throws<InvalidOperationException>(() => retained!.Step(() => { }, () => { }));
    }

    [Fact]
    public void FailureRollsBackFailingStepAndEarlierStepsInReverseOrder()
    {
        List<string> calls = [];
        var primary = new InvalidOperationException("apply failed");
        var actual = Assert.Throws<InvalidOperationException>(() => ProjectSwitchTransaction.Run(transaction =>
        {
            transaction.Step(() => calls.Add("apply A"), () => calls.Add("rollback A"));
            transaction.Step(() => { calls.Add("apply B"); throw primary; }, () => calls.Add("rollback B"));
            transaction.Step(() => calls.Add("apply C"), () => calls.Add("rollback C"));
        }));
        Assert.Same(primary, actual);
        Assert.Equal(new[] { "apply A", "apply B", "rollback B", "rollback A" }, calls);
    }

    [Fact]
    public void RollbackContinuesAfterErrorsAndPreservesAllExceptions()
    {
        var primary = new InvalidOperationException("primary");
        var firstRollback = new IOException("B rollback");
        var secondRollback = new ArgumentException("A rollback");
        List<string> calls = [];
        AggregateException actual = Assert.Throws<AggregateException>(() => ProjectSwitchTransaction.Run(transaction =>
        {
            transaction.Step(() => { }, () => { calls.Add("A"); throw secondRollback; });
            transaction.Step(() => { }, () => { calls.Add("B"); throw firstRollback; });
            throw primary;
        }));
        Assert.Equal(new[] { "B", "A" }, calls);
        Assert.Equal(new Exception[] { primary, firstRollback, secondRollback }, actual.InnerExceptions);
    }

    [Fact]
    public void SwallowedStepFailureStillAbortsTransaction()
    {
        var primary = new InvalidOperationException("failed");
        bool rolledBack = false;
        var actual = Assert.Throws<InvalidOperationException>(() => ProjectSwitchTransaction.Run(transaction =>
        {
            try
            {
                transaction.Step(() => throw primary, () => rolledBack = true);
            }
            catch (InvalidOperationException)
            {
            }
        }));
        Assert.Same(primary, actual);
        Assert.True(rolledBack);
    }

    [Fact]
    public void InvalidStepDoesNotRegisterACompensation()
    {
        bool rolledBack = false;
        Assert.Throws<ArgumentNullException>(() => ProjectSwitchTransaction.Run(transaction =>
        {
            transaction.Step(() => { }, () => rolledBack = true);
            transaction.Step(null!, () => throw new Exception());
        }));
        Assert.True(rolledBack);
    }
}
