using System.Linq;
using Engine.Scene;
using Engine.Scripting;

public sealed class RadioNetwork : ScriptBehaviour
{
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
        if (_identity is null || _network is null)
            return;
        if (_radio is not null)
            _radio.AdvanceAllStations = _network.IsNetworked;
        if (_network.IsClientOnly)
        {
            ApplyState();
            return;
        }
        if (!_network.IsServer)
            return;
        if (Time.TotalTime < _nextSync)
            return;
        _nextSync = Time.TotalTime + 0.1f;
        PublishState();
    }

    public override void OnDisable()
    {
        if (_radio is not null)
            _radio.AdvanceAllStations = false;
    }

    private void PublishState()
    {
        int count = _radio?.Stations.Count ?? 0;
        int[] tracks = new int[count];
        int[] next = new int[count];
        float[] positions = new float[count];
        if (_radio is not null)
        {
            for (int i = 0; i < count; i++)
            {
                tracks[i] = _radio.GetTrack(i);
                next[i] = _radio.GetNext(i);
                positions[i] = _radio.GetPosition(i);
            }
        }
        _identity!.SetPresentationState(VehiclePresentationState.EncodeRadioState(tracks, next, positions, string.Empty));
    }

    private void ApplyState()
    {
        ReadOnlyMemory<byte> state = _identity!.PresentationState;
        if (state.Equals(_lastState))
            return;
        int expectedCount = _radio?.Stations.Count ?? 0;
        if (!VehiclePresentationState.TryReadRadioState(state.Span, expectedCount,
                out int[] tracks, out int[] next, out float[] positions, out _))
            return;
        if (_radio is not null)
            _radio.ApplyStationStates(tracks, next, positions);
        _lastState = state;
    }
}
