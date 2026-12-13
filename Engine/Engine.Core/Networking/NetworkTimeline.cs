using System.Collections.ObjectModel;

namespace Engine.Core.Networking;

public sealed class NetworkTimeline
{
    private readonly INetworkSimulation _simulation;
    private readonly INetworkLocalStateStore? _localState;
    private readonly SortedDictionary<long, NetworkFrame> _predictions = new();
    private readonly SortedDictionary<long, NetworkFrame> _authoritative = new();
    private readonly SortedDictionary<long, object> _states = new();
    private double _accumulatedSeconds;
    private int _operation;

    private readonly struct Operation(NetworkTimeline owner) : IDisposable
    {
        public void Dispose() => Volatile.Write(ref owner._operation, 0);
    }

    private Operation EnterOperation()
    {
        if (Interlocked.CompareExchange(ref _operation, 1, 0) != 0)
            throw new InvalidOperationException("Concurrent or nested network timeline operations are not supported.");
        return new Operation(this);
    }

    public NetworkTimeline(INetworkSimulation simulation, NetworkSettings? settings = null, INetworkLocalStateStore? localState = null)
    {
        _simulation = simulation ?? throw new ArgumentNullException(nameof(simulation));
        _localState = localState;
        Settings = settings ?? new NetworkSettings();
        Settings.Validate();
        _states.Add(0, CaptureLocalState());
    }

    public NetworkSettings Settings { get; }
    public long Tick { get; private set; }
    public bool IsReplaying { get; private set; }
    public long InputTick => checked(Tick + Settings.InputDelay + 1);

    public int Advance(TimeSpan elapsed, Func<long, NetworkFrame> predict, int maxTicks = 8)
    {
        using var operation = EnterOperation();
        ThrowIfReplaying();
        ArgumentNullException.ThrowIfNull(predict);
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTicks);
        var interval = 1.0 / Settings.TickRate;
        _accumulatedSeconds = Math.Min(_accumulatedSeconds + elapsed.TotalSeconds, interval * Settings.HistoryTicks);
        var count = 0;
        while (count < maxTicks && _accumulatedSeconds + 1e-12 >= interval)
        {
            var next = checked(Tick + 1);
            AdvanceOne(predict(next));
            _accumulatedSeconds = Math.Max(0, _accumulatedSeconds - interval);
            count++;
        }

        return count;
    }

    public void AdvanceFixed(NetworkFrame prediction)
    {
        using var operation = EnterOperation();
        ThrowIfReplaying();
        AdvanceOne(prediction);
        _accumulatedSeconds = 0;
    }

    private void AdvanceOne(NetworkFrame prediction)
    {
        ArgumentNullException.ThrowIfNull(prediction);
        long next = checked(Tick + 1);
        NetworkFrame frame = CopyFrame(prediction, next);
        Run(_authoritative.GetValueOrDefault(next) ?? frame);
        _predictions.Add(next, frame);
        Prune();
    }

    public bool ApplyAuthoritativeFrame(NetworkFrame frame)
    {
        using var operation = EnterOperation();
        ThrowIfReplaying();
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Tick <= _states.First().Key || frame.Tick - Tick > Settings.HistoryTicks)
            return false;

        var copy = CopyFrame(frame, frame.Tick);
        var priorAuthority = _authoritative.GetValueOrDefault(frame.Tick);
        var previous = priorAuthority ?? _predictions.GetValueOrDefault(frame.Tick);
        _authoritative[frame.Tick] = copy;
        try
        {
            if (frame.Tick <= Tick && previous is not null && !SameInputs(previous, copy))
                Replay(frame.Tick - 1, _states[frame.Tick - 1]);
        }
        catch
        {
            if (priorAuthority is null)
                _authoritative.Remove(frame.Tick);
            else
                _authoritative[frame.Tick] = priorAuthority;
            throw;
        }

        return true;
    }

    public NetworkSnapshot CaptureSnapshot()
    {
        using var operation = EnterOperation();
        ThrowIfReplaying();
        return new NetworkSnapshot(Tick, _localState is null ? ((byte[])_states[Tick]).ToArray() : SaveState());
    }

    public void ApplySnapshot(NetworkSnapshot snapshot)
    {
        using var operation = EnterOperation();
        ThrowIfReplaying();
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentOutOfRangeException.ThrowIfNegative(snapshot.Tick);
        if (snapshot.State.Length > Settings.MaxStateBytes)
            throw new ArgumentException("Snapshot exceeds the configured size limit.", nameof(snapshot));
        if (snapshot.Tick < _states.First().Key)
            return;

        if (_localState is null)
            Replay(snapshot.Tick, snapshot.State.ToArray());
        else
        {
            object previous = _states[Tick];
            try
            {
                if (snapshot.Tick <= Tick)
                    RestoreLocalState(_states[snapshot.Tick]);
                _simulation.LoadState(snapshot.State.Span);
                Replay(snapshot.Tick, CaptureLocalState());
            }
            catch
            {
                RestoreLocalState(previous);
                throw;
            }
        }
        Prune();
    }

    private void Replay(long tick, object state)
    {
        if (IsReplaying)
            throw new InvalidOperationException("Nested network replay is not supported.");
        var target = Tick;
        var replayed = new List<object> { state };
        IsReplaying = true;
        try
        {
            RestoreLocalState(state);
            for (var next = tick; next < target;)
            {
                next++;
                var frame = _authoritative.GetValueOrDefault(next) ?? _predictions[next];
                _simulation.Step(next, frame.Inputs);
                replayed.Add(CaptureLocalState());
            }
        }
        catch
        {
            RestoreLocalState(_states[target]);
            throw;
        }
        finally
        {
            IsReplaying = false;
        }

        if (tick > target)
        {
            _states.Clear();
            _accumulatedSeconds = 0;
        }
        for (int i = 0; i < replayed.Count; i++)
            _states[tick + i] = replayed[i];
        Tick = Math.Max(target, tick);
    }

    private void Run(NetworkFrame frame)
    {
        try
        {
            _simulation.Step(frame.Tick, frame.Inputs);
            _states[frame.Tick] = CaptureLocalState();
            Tick = frame.Tick;
        }
        catch
        {
            RestoreLocalState(_states[Tick]);
            throw;
        }
    }

    private byte[] SaveState()
    {
        var state = _simulation.SaveState();
        if (state.Length > Settings.MaxStateBytes)
            throw new InvalidOperationException("Simulation state exceeds the configured size limit.");
        return state.ToArray();
    }

    private object CaptureLocalState() => _localState?.Capture() ?? (_localState is null
        ? SaveState() : throw new InvalidOperationException("Local state capture returned null."));

    private void RestoreLocalState(object state)
    {
        if (_localState is null)
            _simulation.LoadState((byte[])state);
        else
            _localState.Restore(state);
    }

    private void ThrowIfReplaying()
    {
        if (IsReplaying)
            throw new InvalidOperationException("Network timeline cannot be advanced while replaying.");
    }

    private NetworkFrame CopyFrame(NetworkFrame frame, long expectedTick)
    {
        if (frame.Tick != expectedTick || frame.Inputs.Count > Settings.MaxPlayers)
            throw new ArgumentException("Invalid frame tick or player count.", nameof(frame));

        var inputs = new SortedDictionary<int, ReadOnlyMemory<byte>>();
        foreach (var (player, input) in frame.Inputs)
        {
            if (player <= 0 || input.Length > Settings.MaxInputBytes)
                throw new ArgumentException("Invalid player ID or input size.", nameof(frame));
            inputs.Add(player, input.ToArray());
        }

        return new NetworkFrame(frame.Tick, new ReadOnlyDictionary<int, ReadOnlyMemory<byte>>(inputs));
    }

    private static bool SameInputs(NetworkFrame left, NetworkFrame right)
    {
        if (left.Inputs.Count != right.Inputs.Count)
            return false;
        foreach (var (player, input) in left.Inputs)
            if (!right.Inputs.TryGetValue(player, out var value) || !input.Span.SequenceEqual(value.Span))
                return false;
        return true;
    }

    private void Prune()
    {
        var oldest = Math.Max(0, Tick - Settings.HistoryTicks);
        while (_states.First().Key < oldest)
            _states.Remove(_states.First().Key);
        while (_predictions.Count > 0 && _predictions.First().Key <= oldest)
            _predictions.Remove(_predictions.First().Key);
        while (_authoritative.Count > 0 && _authoritative.First().Key <= oldest)
            _authoritative.Remove(_authoritative.First().Key);
    }
}
