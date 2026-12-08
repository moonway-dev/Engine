using System;
using System.Buffers.Binary;
using System.Linq;
using Engine.Scene;
using Engine.Scripting;

public sealed class RadioNetwork : ScriptBehaviour
{
    private const int Magic = 0x52414449;
    private NetworkManager? _network;
    private NetworkIdentity? _identity;
    private RadioManager? _radio;
    private ReadOnlyMemory<byte> _lastState;
    private float _nextSync;

    public override void OnStart()
    {
        _network = Scene.EnumerateHierarchy().SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>()).FirstOrDefault();
        _identity = Owner.GetComponent<NetworkIdentity>();
        _radio = Owner.GetComponent<RadioManager>();
    }

    public override void OnUpdate()
    {
        if (_radio is null || _identity is null || _network is null)
            return;
        _radio.AdvanceAllStations = _network.Mode != NetworkMode.Offline;
        if (_network.Mode == NetworkMode.Client)
        {
            ApplyState();
            return;
        }
        if (_network.Mode is not (NetworkMode.Server or NetworkMode.Host) || Time.TotalTime < _nextSync)
            return;
        int count = _radio.Stations.Count;
        if (count > (NetworkIdentity.MaxPresentationStateBytes - 8) / 12)
            return;
        _nextSync = Time.TotalTime + 0.1f;
        byte[] data = new byte[8 + count * 12];
        BinaryPrimitives.WriteInt32LittleEndian(data, Magic);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), count);
        for (int i = 0; i < count; i++)
        {
            int offset = 8 + i * 12;
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), _radio.GetTrack(i));
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset + 4), _radio.GetNext(i));
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset + 8), _radio.GetPosition(i));
        }
        _identity.SetPresentationState(data);
    }

    public override void OnDisable()
    {
        if (_radio is not null)
            _radio.AdvanceAllStations = false;
    }

    private void ApplyState()
    {
        ReadOnlyMemory<byte> state = _identity!.PresentationState;
        if (state.Equals(_lastState))
            return;
        ReadOnlySpan<byte> data = state.Span;
        if (data.Length < 8 || BinaryPrimitives.ReadInt32LittleEndian(data) != Magic)
            return;
        int count = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        if (count != _radio!.Stations.Count || count < 0 || count > (NetworkIdentity.MaxPresentationStateBytes - 8) / 12 || data.Length != 8 + count * 12)
            return;
        int[] tracks = new int[count];
        int[] next = new int[count];
        float[] positions = new float[count];
        for (int i = 0; i < count; i++)
        {
            int offset = 8 + i * 12;
            tracks[i] = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
            next[i] = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 4)..]);
            positions[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(offset + 8)..]);
        }
        if (_radio.ApplyStationStates(tracks, next, positions))
            _lastState = state;
    }
}
