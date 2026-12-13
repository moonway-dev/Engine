using Engine.Core;
using Engine.Scene;

namespace Engine.Physics.Networking;

internal sealed partial class SceneNetworkSession
{
    private readonly record struct TickInput(NetworkInputFrame Frame, bool Authoritative);
    private readonly SortedDictionary<long, TickInput> _inputs = [];
    private readonly SortedDictionary<long, PhysicsRollbackSnapshot> _checkpoints = [];
    private readonly Dictionary<long, FrameTime> _times = [];
    internal bool Predicting { get; }
    private long _confirmedTick;

    private void RememberInput(long tick, NetworkInputCommand command)
    {
        var commands = _inputs.TryGetValue(tick, out var previous)
            ? previous.Frame.Commands.Append(command).OrderBy(input => input.EntityId).ToArray()
            : [command];
        _inputs[tick] = new(new NetworkInputFrame(tick, commands), false);
    }

    private NetworkInputFrame InputsAt(long tick) =>
        _inputs.TryGetValue(tick, out var input) ? input.Frame : new(tick, []);

    private static bool Matches(NetworkInputFrame predicted, NetworkInputFrame received)
    {
        if (predicted.Tick != received.Tick || predicted.Commands.Count != received.Commands.Count)
            return false;
        for (int i = 0; i < predicted.Commands.Count; i++)
        {
            var a = predicted.Commands[i];
            var b = received.Commands[i];
            if (a.EntityId != b.EntityId || a.PlayerId != b.PlayerId || !a.Input.Span.SequenceEqual(b.Input.Span))
                return false;
        }
        return true;
    }

    private void DispatchTick(NetworkInputFrame frame)
    {
        if (frame.Tick != Manager.SimulationTick)
            throw new InvalidOperationException("Input does not belong to the current network tick.");
        foreach (var command in frame.Commands)
            if (_identities.TryGetValue(command.EntityId, out var identity) && identity.IsActiveInHierarchy
                && identity.OwnerId == command.PlayerId)
                Manager.DispatchInput(identity, command.Input);
    }

    public void ValidatePreparedStep()
    {
        if (Predicting && _hasSnapshot && !_fixedStepPrepared)
            throw new InvalidOperationException("A predicted step requires fresh input preparation.");
    }

    private void PreparePrediction(FrameTime time)
    {
        if (_fixedStepPrepared)
            throw new InvalidOperationException("The predicted step has already been prepared.");
        if (_checkpoints.Count == 0)
        {
            _confirmedTick = _tick;
            _checkpoints.Add(_tick, _physics.CaptureRollbackState());
        }

        var snapshot = Interlocked.Exchange(ref _received, null);
        long rewind = _tick;
        while (_receivedFrames.Reader.TryRead(out var frame))
        {
            if (frame.Tick > _checkpoints.First().Key && frame.Tick - _tick <= _settings.HistoryTicks)
            {
                if (frame.Tick <= _tick && !Matches(InputsAt(frame.Tick), frame))
                    rewind = Math.Min(rewind, frame.Tick - 1);
                _inputs[frame.Tick] = new(frame, true);
            }
            Manager.DispatchAuthoritativeInput(frame);
        }

        if (snapshot is not null && snapshot.Tick > _confirmedTick && snapshot.Tick >= _checkpoints.First().Key)
        {
            if (snapshot.Tick > _tick || ChangesTopology(snapshot))
            {
                ApplySnapshot(snapshot);
                _checkpoints.Clear();
                _times.Clear();
                _checkpoints.Add(_tick, _physics.CaptureRollbackState());
            }
            else if (snapshot.Tick == _tick && rewind == _tick)
            {
                ApplySnapshot(snapshot);
                _checkpoints[_tick] = _physics.CaptureRollbackState();
            }
            else
                Reconcile(Math.Min(rewind, snapshot.Tick), snapshot);
            _confirmedTick = snapshot.Tick;
            PrunePrediction(_confirmedTick);
        }
        else if (rewind < _tick)
            Reconcile(rewind, null);

        long next = checked(_tick + 1);
        _times[next] = time with { FixedTick = (ulong)next };
        Manager.SimulationTick = next;
        try
        {
            DispatchTick(InputsAt(next));
            _fixedStepPrepared = true;
        }
        catch
        {
            Manager.SimulationTick = _tick;
            _times.Remove(next);
            _physics.RestoreRollbackState(_checkpoints[_tick]);
            throw;
        }
    }

    private bool ChangesTopology(Update snapshot)
    {
        if (snapshot.Players.Count != _players.Count
            || snapshot.Players.Any(pair => !_players.TryGetValue(pair.Key, out var player) || player.NetworkId != pair.Value))
            return true;
        foreach (var (id, entity) in _entities)
        {
            if (!snapshot.States.TryGetValue(id, out var state))
            {
                if (entity.OwnerOnly && entity.Transform.Owner.Active)
                    return true;
                continue;
            }
            if ((entity.OwnerOnly || entity.Visibility is not null) && state.Active is { } active && entity.Transform.Owner.Active != active
                || entity.Settings?.SynchronizeScale == true && state.Scale is { } scale && entity.Transform.LocalScale != scale)
                return true;
        }
        return false;
    }

    private void Reconcile(long start, Update? snapshot)
    {
        long target = _tick;
        var replacements = new List<PhysicsRollbackSnapshot>(checked((int)(target - start + 1)));
        bool replaying = Manager.IsReplaying;
        Manager.IsReplaying = true;
        try
        {
            _physics.RestoreRollbackState(_checkpoints[start]);
            for (long tick = start; tick <= target; tick++)
            {
                Manager.SimulationTick = tick;
                if (tick != start)
                    _physics.ReplayNetworkStep(_times[tick], InputsAt(tick), DispatchTick);
                if (snapshot?.Tick == tick)
                    ApplySnapshot(snapshot);
                replacements.Add(_physics.CaptureRollbackState());
            }
        }
        catch
        {
            _physics.RestoreRollbackState(_checkpoints[target]);
            throw;
        }
        finally
        {
            Manager.IsReplaying = replaying;
            Manager.SimulationTick = _tick = target;
        }
        for (int i = 0; i < replacements.Count; i++)
            _checkpoints[start + i] = replacements[i];
    }

    private void CompletePrediction()
    {
        _checkpoints[_tick + 1] = _physics.CaptureRollbackState();
        _tick++;
        _fixedStepPrepared = false;
        PrunePrediction(_tick - _settings.HistoryTicks);
    }

    private void PrunePrediction(long oldest)
    {
        while (_checkpoints.Count > 0 && _checkpoints.First().Key < oldest)
        {
            long tick = _checkpoints.First().Key;
            _checkpoints.Remove(tick);
            _times.Remove(tick + 1);
        }
        while (_inputs.Count > 0 && _inputs.First().Key <= oldest)
            _inputs.Remove(_inputs.First().Key);
    }
}
