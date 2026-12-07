using System.Collections.ObjectModel;

namespace Engine.Core.Networking;

public sealed class NetworkTimeline
{
    private readonly INetworkSimulation _simulation;
    private readonly SortedDictionary<long, NetworkFrame> _predictions = new();
    private readonly SortedDictionary<long, NetworkFrame> _authoritative = new();
    private readonly SortedDictionary<long, byte[]> _states = new();
    private double _accumulatedSeconds;

    public NetworkTimeline(INetworkSimulation simulation, NetworkSettings? settings = null)
    {
        _simulation = simulation ?? throw new ArgumentNullException(nameof(simulation));
        Settings = settings ?? new NetworkSettings();
        Settings.Validate();
        _states.Add(0, SaveState());
    }

    public NetworkSettings Settings { get; }
    public long Tick { get; private set; }
    public long InputTick => checked(Tick + Settings.InputDelay + 1);

    public int Advance(TimeSpan elapsed, Func<long, NetworkFrame> predict, int maxTicks = 8)
    {
        ArgumentNullException.ThrowIfNull(predict);
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTicks);
        var interval = 1.0 / Settings.TickRate;
        _accumulatedSeconds = Math.Min(_accumulatedSeconds + elapsed.TotalSeconds, interval * Settings.HistoryTicks);
        var count = 0;
        while (count < maxTicks && _accumulatedSeconds >= interval)
        {
            var next = checked(Tick + 1);
            var frame = CopyFrame(predict(next), next);
            Run(_authoritative.GetValueOrDefault(next) ?? frame);
            _predictions.Add(next, frame);
            _accumulatedSeconds -= interval;
            count++;
            Prune();
        }

        return count;
    }

    public bool ApplyAuthoritativeFrame(NetworkFrame frame)
    {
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

    public NetworkSnapshot CaptureSnapshot() => new(Tick, _states[Tick].ToArray());

    public void ApplySnapshot(NetworkSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentOutOfRangeException.ThrowIfNegative(snapshot.Tick);
        if (snapshot.State.Length > Settings.MaxStateBytes)
            throw new ArgumentException("Snapshot exceeds the configured size limit.", nameof(snapshot));
        if (snapshot.Tick < _states.First().Key)
            return;

        Replay(snapshot.Tick, snapshot.State.ToArray());
        Prune();
    }

    private void Replay(long tick, byte[] state)
    {
        var target = Tick;
        var replayed = new List<byte[]> { state };
        try
        {
            _simulation.LoadState(state);
            for (var next = tick; next < target;)
            {
                next++;
                var frame = _authoritative.GetValueOrDefault(next) ?? _predictions[next];
                _simulation.Step(next, frame.Inputs);
                replayed.Add(SaveState());
            }
        }
        catch
        {
            _simulation.LoadState(_states[target]);
            throw;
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
            _states[frame.Tick] = SaveState();
            Tick = frame.Tick;
        }
        catch
        {
            _simulation.LoadState(_states[Tick]);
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
