using Engine.Animation;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Physics.Networking;

internal sealed record SceneNetworkPose(Vector3 Position, Quaternion Rotation, Vector3 LinearVelocity = default, Vector3 AngularVelocity = default)
{
    public bool HasVelocity => LinearVelocity != Vector3.Zero || AngularVelocity != Vector3.Zero;
}
internal sealed record SceneNetworkEntityState(SceneNetworkPose? Pose, Vector3? Scale, bool? Active, SceneNetworkAnimation? Animation, ReadOnlyMemory<byte> PresentationState);

internal sealed record SceneNetworkAnimation(string State, float Time, float Speed, bool Playing, bool Loop, Dictionary<string, float> Parameters)
{
    public static SceneNetworkAnimation Capture(AnimationMixer mixer) => mixer switch
    {
        AnimationPlayer player => new(player.CurrentAnimation, player.CurrentAnimationPosition, player.SpeedScale,
            player.IsPlaying, player.Loop, new(mixer.Parameters, StringComparer.Ordinal)),
        AnimationTree tree => new(tree.Playback?.CurrentNode ?? "", 0, 1, tree.Playback?.IsPlaying == true,
            false, new(mixer.Parameters, StringComparer.Ordinal)),
        _ => throw new InvalidOperationException("Unsupported network animator.")
    };

    public void Apply(AnimationMixer mixer, bool synchronizeTime)
    {
        foreach (var key in mixer.Parameters.Keys.Where(key => !Parameters.ContainsKey(key)).ToArray())
            mixer.Parameters.Remove(key);
        foreach (var (key, value) in Parameters)
            mixer.SetParameter(key, value);

        if (mixer is AnimationTree { Playback: { } playback })
        {
            if (!Playing && playback.IsPlaying)
                playback.Stop();
            else if (Playing && State.Length > 0 && (!playback.IsPlaying || playback.CurrentNode != State))
                playback.Start(State);
            return;
        }

        if (mixer is not AnimationPlayer player)
            return;
        bool changed = player.CurrentAnimation != State;
        if (State.Length == 0 || !player.HasAnimation(State))
        {
            if (player.IsPlaying)
                player.Pause();
            return;
        }

        player.Loop = Loop;
        if (changed || Playing && !player.IsPlaying)
            player.Play(State);
        player.SpeedScale = Speed;
        if (!Playing && player.IsPlaying)
            player.Pause();
        if (synchronizeTime && (changed || MathF.Abs(player.CurrentAnimationPosition - Time) > (Playing ? 0.1f : 0.001f)))
            player.Seek(Time, update: true);
    }
}

internal static class SceneNetworkSnapshot
{
    private const uint Version = 0x364E4353;
    private const int MinEntityBytes = sizeof(int) + sizeof(byte);

    public static byte[] Encode(Dictionary<int, SceneNetworkEntityState> states, IReadOnlyDictionary<int, int> players, int maxBytes)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(Version);
        writer.Write((ushort)players.Count);
        foreach (var (player, entity) in players.OrderBy(entry => entry.Key))
        {
            writer.Write(player);
            writer.Write(entity);
        }
        foreach (var (id, state) in states.OrderBy(entry => entry.Key))
        {
            writer.Write(id);
            writer.Write((byte)((state.Pose is null ? 0 : 1) | (state.Scale.HasValue ? 2 : 0)
                | (state.Active.HasValue ? 4 : 0) | (state.Animation is null ? 0 : 8) | (state.PresentationState.IsEmpty ? 0 : 16)
                | (state.Pose?.HasVelocity == true ? 32 : 0)));
            if (state.Pose is { } pose)
            {
                WriteVector(writer, pose.Position);
                writer.Write(pose.Rotation.X);
                writer.Write(pose.Rotation.Y);
                writer.Write(pose.Rotation.Z);
                writer.Write(pose.Rotation.W);
                if (pose.HasVelocity)
                {
                    WriteVector(writer, pose.LinearVelocity);
                    WriteVector(writer, pose.AngularVelocity);
                }
            }
            if (state.Scale is { } scale)
                WriteVector(writer, scale);
            if (state.Active is { } active)
                writer.Write(active);
            if (state.Animation is { } animation)
            {
                WriteName(writer, animation.State);
                writer.Write(animation.Time);
                writer.Write(animation.Speed);
                writer.Write(animation.Playing);
                writer.Write(animation.Loop);
                if (animation.Parameters.Count > 256)
                    throw new InvalidDataException("A network animator supports up to 256 parameters.");
                writer.Write((ushort)animation.Parameters.Count);
                foreach (var (key, value) in animation.Parameters.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                {
                    WriteName(writer, key);
                    writer.Write(value);
                }
            }
            if (!state.PresentationState.IsEmpty)
            {
                writer.Write((ushort)state.PresentationState.Length);
                writer.Write(state.PresentationState.Span);
            }
            if (buffer.Length > maxBytes)
                throw new InvalidDataException("Scene snapshot exceeds the network state size limit.");
        }
        return buffer.ToArray();
    }

    public static (Dictionary<int, SceneNetworkEntityState> States, Dictionary<int, int> Players) Decode(ReadOnlyMemory<byte> data)
    {
        using var stream = new MemoryStream(data.ToArray(), writable: false);
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != Version)
            throw new InvalidDataException("Unsupported scene network protocol version.");
        int playerCount = reader.ReadUInt16();
        if (playerCount > 256)
            throw new InvalidDataException("Invalid scene player count.");
        var players = new Dictionary<int, int>(playerCount);
        var entityIds = new HashSet<int>();
        for (int i = 0; i < playerCount; i++)
        {
            int player = reader.ReadInt32();
            int entity = reader.ReadInt32();
            if (player is < 1 or > 256 || entity <= 0 || !players.TryAdd(player, entity) || !entityIds.Add(entity))
                throw new InvalidDataException("Invalid scene player entity.");
        }
        var states = new Dictionary<int, SceneNetworkEntityState>();
        while (stream.Position < stream.Length)
        {
            if (stream.Length - stream.Position < MinEntityBytes)
                throw new InvalidDataException("Invalid scene entity record.");
            int id = reader.ReadInt32();
            byte flags = reader.ReadByte();
            if (id <= 0 || flags is 0 or > 63 || (flags & 33) == 32)
                throw new InvalidDataException("Invalid scene entity ID or flags.");
            SceneNetworkPose? pose = (flags & 1) == 0 ? null : new(ReadVector(reader),
                new Quaternion(ReadFloat(reader), ReadFloat(reader), ReadFloat(reader), ReadFloat(reader)));
            if ((flags & 32) != 0)
                pose = pose! with { LinearVelocity = ReadVector(reader), AngularVelocity = ReadVector(reader) };
            Vector3? scale = (flags & 2) != 0 ? ReadVector(reader) : null;
            bool? active = (flags & 4) != 0 ? reader.ReadBoolean() : null;
            SceneNetworkAnimation? animation = (flags & 8) != 0 ? ReadAnimation(reader) : null;
            if (!states.TryAdd(id, new SceneNetworkEntityState(pose, scale, active, animation, (flags & 16) != 0 ? ReadPresentationState(reader) : default)))
                throw new InvalidDataException("Duplicate entity in scene snapshot.");
        }
        return (states, players);
    }

    private static byte[] ReadPresentationState(BinaryReader reader)
    {
        int length = reader.ReadUInt16();
        if (length is < 1 or > NetworkIdentity.MaxPresentationStateBytes)
            throw new InvalidDataException("Invalid presentation state size.");
        byte[] state = reader.ReadBytes(length);
        if (state.Length != length)
            throw new EndOfStreamException();
        return state;
    }

    private static SceneNetworkAnimation ReadAnimation(BinaryReader reader)
    {
        string state = ReadName(reader);
        float time = ReadFloat(reader);
        float speed = ReadFloat(reader);
        bool playing = reader.ReadBoolean();
        bool loop = reader.ReadBoolean();
        int count = reader.ReadUInt16();
        if (count > 256)
            throw new InvalidDataException("Invalid animation parameter count.");
        var parameters = new Dictionary<string, float>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
            if (!parameters.TryAdd(ReadName(reader), ReadFloat(reader)))
                throw new InvalidDataException("Duplicate animation parameter.");
        return new SceneNetworkAnimation(state, time, speed, playing, loop, parameters);
    }

    private static void WriteVector(BinaryWriter writer, Vector3 vector)
    {
        writer.Write(vector.X);
        writer.Write(vector.Y);
        writer.Write(vector.Z);
    }

    private static Vector3 ReadVector(BinaryReader reader) => new(ReadFloat(reader), ReadFloat(reader), ReadFloat(reader));

    private static float ReadFloat(BinaryReader reader)
    {
        float value = reader.ReadSingle();
        return float.IsFinite(value) ? value : throw new InvalidDataException("Invalid network state value.");
    }

    private static void WriteName(BinaryWriter writer, string value)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value);
        if (bytes.Length > 1024)
            throw new InvalidDataException("Network animation names must fit in 1024 UTF-8 bytes.");
        writer.Write((ushort)bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadName(BinaryReader reader)
    {
        int length = reader.ReadUInt16();
        if (length > 1024)
            throw new InvalidDataException("Invalid animation name size.");
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException();
        return System.Text.Encoding.UTF8.GetString(bytes);
    }
}
