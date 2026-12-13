using System.Buffers.Binary;

namespace Engine.Core.Networking;

internal readonly record struct NetworkPacketHeader(NetworkPacketKind Kind, long Tick, int Length)
{
    public const int Size = 13;

    public static byte[] Encode(NetworkPacket packet, NetworkSettings settings)
    {
        Validate(packet.Kind, packet.Tick, packet.Payload.Length, settings);
        var header = new byte[Size];
        header[0] = (byte)packet.Kind;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(1), packet.Tick);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(9), packet.Payload.Length);
        return header;
    }

    public static NetworkPacketHeader Decode(ReadOnlySpan<byte> header, NetworkSettings settings)
    {
        if (header.Length != Size)
            throw new InvalidDataException("Invalid network packet header size.");
        var kind = (NetworkPacketKind)header[0];
        long tick = BinaryPrimitives.ReadInt64LittleEndian(header[1..]);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header[9..]);
        Validate(kind, tick, length, settings);
        return new NetworkPacketHeader(kind, tick, length);
    }

    private static void Validate(NetworkPacketKind kind, long tick, int length, NetworkSettings settings)
    {
        var maxLength = kind switch
        {
            NetworkPacketKind.Welcome => sizeof(int),
            NetworkPacketKind.Input => settings.MaxInputBytes,
            NetworkPacketKind.ScheduledInput => settings.MaxInputBytes,
            NetworkPacketKind.SceneInputFrame => settings.MaxStateBytes,
            NetworkPacketKind.SceneCapabilities => 0,
            NetworkPacketKind.PlayerPrefabSelection => sizeof(int),
            NetworkPacketKind.Frame => settings.MaxPlayers * (2 * sizeof(int) + settings.MaxInputBytes),
            NetworkPacketKind.Snapshot => settings.MaxStateBytes,
            NetworkPacketKind.OwnerState => Math.Min(settings.MaxStateBytes, NetworkConnection.MaxOwnerStateBytes),
            _ => -1
        };
        if (tick < 0 || length < 0 || length > maxLength || kind == NetworkPacketKind.Welcome && length != sizeof(int))
            throw new InvalidDataException("Invalid network packet header.");
    }
}
