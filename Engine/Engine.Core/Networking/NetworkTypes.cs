namespace Engine.Core.Networking;

public sealed record NetworkSettings
{
    public int TickRate { get; init; } = 60;
    public int InputDelay { get; init; } = 2;
    public int HistoryTicks { get; init; } = 120;
    public int MaxPlayers { get; init; } = 16;
    public int MaxInputBytes { get; init; } = 256;
    public int MaxStateBytes { get; init; } = 1024 * 1024;

    internal void Validate()
    {
        if (TickRate is < 1 or > 240) throw new ArgumentOutOfRangeException(nameof(TickRate));
        if (HistoryTicks is < 2 or > 4096) throw new ArgumentOutOfRangeException(nameof(HistoryTicks));
        if (InputDelay < 0 || InputDelay >= HistoryTicks) throw new ArgumentOutOfRangeException(nameof(InputDelay));
        if (MaxPlayers is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(MaxPlayers));
        if (MaxInputBytes is < 1 or > 32768) throw new ArgumentOutOfRangeException(nameof(MaxInputBytes));
        if (MaxStateBytes is < 1 or > 16777216) throw new ArgumentOutOfRangeException(nameof(MaxStateBytes));
    }
}

public interface INetworkSimulation
{
    byte[] SaveState();
    void LoadState(ReadOnlySpan<byte> state);
    void Step(long tick, IReadOnlyDictionary<int, ReadOnlyMemory<byte>> inputs);
}

public interface INetworkLocalStateStore
{
    object Capture();
    void Restore(object state);
}

public record NetworkFrame(long Tick, IReadOnlyDictionary<int, ReadOnlyMemory<byte>> Inputs);

public record NetworkSnapshot(long Tick, ReadOnlyMemory<byte> State);
