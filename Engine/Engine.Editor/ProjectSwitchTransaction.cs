using System.Runtime.ExceptionServices;

namespace Engine.Editor;

public sealed class ProjectSwitchTransaction
{
    private readonly List<Action> _rollback = [];
    private bool _active = true;
    private ExceptionDispatchInfo? _stepFailure;

    private ProjectSwitchTransaction() { }

    public static void Run(Action<ProjectSwitchTransaction> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var transaction = new ProjectSwitchTransaction();
        try
        {
            action(transaction);
            transaction._stepFailure?.Throw();
            transaction._active = false;
            transaction._rollback.Clear();
        }
        catch (Exception exception)
        {
            transaction._active = false;
            ExceptionDispatchInfo primary = transaction._stepFailure ?? ExceptionDispatchInfo.Capture(exception);
            List<Exception> errors = [primary.SourceException];
            for (int index = transaction._rollback.Count - 1; index >= 0; index--)
            {
                try
                {
                    transaction._rollback[index]();
                }
                catch (Exception rollbackError)
                {
                    errors.Add(rollbackError);
                }
            }
            transaction._rollback.Clear();
            if (errors.Count == 1)
                primary.Throw();
            throw new AggregateException("Project switch failed and rollback encountered errors.", errors);
        }
    }

    public void Step(Action apply, Action rollback)
    {
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(rollback);
        if (!_active || _stepFailure is not null)
            throw new InvalidOperationException("The project switch transaction is no longer active.");
        _rollback.Add(rollback);
        try
        {
            apply();
        }
        catch (Exception exception)
        {
            _stepFailure = ExceptionDispatchInfo.Capture(exception);
            throw;
        }
    }
}
