using System.Buffers.Binary;

namespace Engine.Physics.Networking;

internal readonly record struct SceneInputCommand(int PlayerId, int EntityId, ReadOnlyMemory<byte> Input);

internal static class SceneInputFrame
{
    internal const int HeaderSize = sizeof(int) * 2 + sizeof(ushort);
    internal const int MaxCommands = 256;

    public static byte[] Encode(IReadOnlyCollection<SceneInputCommand> commands, int maxInputBytes, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(commands);
        if (maxInputBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(maxInputBytes));
        if (commands.Count > MaxCommands)
            throw new InvalidDataException("An input frame supports up to 256 commands.");

        var ordered = commands.OrderBy(command => command.PlayerId).ThenBy(command => command.EntityId).ToArray();
        var keys = new HashSet<(int PlayerId, int EntityId)>();
        int size = sizeof(ushort);
        if (size > maxBytes)
            throw new InvalidDataException("Input frame exceeds the configured size limit.");
        foreach (SceneInputCommand command in ordered)
        {
            if (command.PlayerId <= 0 || command.EntityId <= 0)
                throw new InvalidDataException("Input command IDs must be positive.");
            if (!keys.Add((command.PlayerId, command.EntityId)))
                throw new InvalidDataException("An input frame cannot contain duplicate player/entity commands.");
            if (command.Input.Length > maxInputBytes || command.Input.Length > ushort.MaxValue)
                throw new InvalidDataException("Input command exceeds the configured size limit.");
            size = checked(size + HeaderSize + command.Input.Length);
            if (size > maxBytes)
                throw new InvalidDataException("Input frame exceeds the configured size limit.");
        }

        byte[] payload = new byte[size];
        Span<byte> destination = payload;
        BinaryPrimitives.WriteUInt16LittleEndian(destination, checked((ushort)ordered.Length));
        destination = destination[sizeof(ushort)..];
        foreach (SceneInputCommand command in ordered)
        {
            BinaryPrimitives.WriteInt32LittleEndian(destination, command.PlayerId);
            BinaryPrimitives.WriteInt32LittleEndian(destination[sizeof(int)..], command.EntityId);
            BinaryPrimitives.WriteUInt16LittleEndian(destination[(sizeof(int) * 2)..], checked((ushort)command.Input.Length));
            command.Input.Span.CopyTo(destination[HeaderSize..]);
            destination = destination[(HeaderSize + command.Input.Length)..];
        }
        return payload;
    }

    public static IReadOnlyList<SceneInputCommand> Decode(ReadOnlyMemory<byte> payload, int maxInputBytes)
    {
        if (maxInputBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(maxInputBytes));
        ReadOnlySpan<byte> source = payload.Span;
        if (source.Length < sizeof(ushort))
            throw new InvalidDataException("Input frame is truncated.");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(source);
        if (count > MaxCommands)
            throw new InvalidDataException("An input frame supports up to 256 commands.");
        source = source[sizeof(ushort)..];
        var commands = new SceneInputCommand[count];
        var keys = new HashSet<(int PlayerId, int EntityId)>();
        for (int i = 0; i < count; i++)
        {
            if (source.Length < HeaderSize)
                throw new InvalidDataException("Input frame command is truncated.");
            int playerId = BinaryPrimitives.ReadInt32LittleEndian(source);
            int entityId = BinaryPrimitives.ReadInt32LittleEndian(source[sizeof(int)..]);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(source[(sizeof(int) * 2)..]);
            source = source[HeaderSize..];
            if (playerId <= 0 || entityId <= 0)
                throw new InvalidDataException("Input command IDs must be positive.");
            if (!keys.Add((playerId, entityId)))
                throw new InvalidDataException("An input frame cannot contain duplicate player/entity commands.");
            if (length > maxInputBytes || source.Length < length)
                throw new InvalidDataException("Input command is truncated or exceeds the configured size limit.");
            commands[i] = new SceneInputCommand(playerId, entityId, source[..length].ToArray());
            source = source[length..];
        }
        if (!source.IsEmpty)
            throw new InvalidDataException("Input frame contains trailing data.");
        return commands;
    }
}
