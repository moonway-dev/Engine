using System.Buffers.Binary;
using System.Text;

internal static class VehiclePresentationState
{
    private const int RadioMagic = 0x52414449;

    public static byte[] EncodeRadioState(int[] tracks, int[] next, float[] positions, string username)
    {
        byte[] name = Encoding.UTF8.GetBytes(Normalize(username));
        byte[] data = new byte[10 + tracks.Length * 12 + name.Length];
        BinaryPrimitives.WriteInt32LittleEndian(data, RadioMagic);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), tracks.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)name.Length);
        for (int i = 0; i < tracks.Length; i++)
        {
            int offset = 10 + i * 12;
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), tracks[i]);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset + 4), next[i]);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset + 8), positions[i]);
        }
        name.CopyTo(data.AsSpan(10 + tracks.Length * 12));
        return data;
    }

    public static bool TryReadRadioState(ReadOnlySpan<byte> data, int expectedCount,
        out int[] tracks, out int[] next, out float[] positions, out string username)
    {
        tracks = [];
        next = [];
        positions = [];
        username = string.Empty;
        if (data.Length < 8 || BinaryPrimitives.ReadInt32LittleEndian(data) != RadioMagic)
            return false;
        int count = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        if (count != expectedCount || count < 0 || count > (1024 - 10) / 12)
            return false;
        int header;
        int nameLength;
        if (data.Length == 8 + count * 12)
        {
            header = 8;
            nameLength = 0;
        }
        else if (data.Length >= 10)
        {
            header = 10;
            nameLength = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
            if (nameLength > 128 || data.Length != header + count * 12 + nameLength)
                return false;
        }
        else
        {
            return false;
        }
        tracks = new int[count];
        next = new int[count];
        positions = new float[count];
        for (int i = 0; i < count; i++)
        {
            int offset = header + i * 12;
            tracks[i] = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
            next[i] = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 4)..]);
            positions[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(offset + 8)..]);
        }
        if (nameLength > 0)
            username = Normalize(Encoding.UTF8.GetString(data[(header + count * 12)..]));
        return true;
    }

    private static string Normalize(string username)
    {
        string value = username.Trim();
        if (value.Length > 32)
            value = value[..32];
        return value;
    }
}

public sealed record VehicleCommand(byte Flags, string Username, bool HeadlightsOn = false, bool RespawnRequested = false);
public sealed record VehicleState(string Username, float Smoke, VehicleWheelPresentation[] Wheels, float EngineRpm = 0f, float Throttle = 0f, float FrontSmoke = 0f, bool Headlights = false);
public readonly record struct VehicleWheelPresentation(float Travel, float Roll, float Steering);
