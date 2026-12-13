using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Audio;
using Engine.Scene;
using Engine.Scripting;

public sealed class RadioTrack
{
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    [InspectorAssetDrop("Audio")]
    public string Clip { get; set; } = string.Empty;
}

public sealed class RadioStation
{
    public string Name { get; set; } = string.Empty;
    [InspectorAssetDrop("Texture")]
    public string Logo { get; set; } = string.Empty;
    [InspectorRange(0f, 1f)]
    public float Tint { get; set; } = 0.58f;
    public List<RadioTrack> Tracks { get; set; } = [];
}

public sealed class RadioManager : ScriptBehaviour
{
    private sealed class StationState
    {
        public int Track;
        public int Next;
        public float Position;
    }

    private sealed class LocalAudio
    {
        public required GameObject Owner;
        public required AudioSource Source;
    }

    static RadioManager()
    {
        SceneSerializer.RegisterSupportedType(typeof(RadioStation));
        SceneSerializer.RegisterSupportedType(typeof(RadioTrack));
    }

    public List<RadioStation> Stations = [];
    public bool BackgroundStations = true;
    public bool StartPowered = true;
    [InspectorRange(0f, 1f)]
    public float Volume = 0.8f;
    public string LocalPlayerTag = "Player";
    [SceneIgnore, InspectorHidden]
    public bool AdvanceAllStations { get; set; }

    private readonly List<StationState> _states = [];
    private readonly Dictionary<Guid, LocalAudio> _players = [];
    private bool _initialized;
    private bool _powered;
    private int _active;

    public int ActiveStation => _active;
    public bool Powered => _powered;
    public int CurrentTrack => _states.Count > _active ? _states[_active].Track : 0;

    public override void OnStart() => Initialize();

    private void Initialize()
    {
        if (_initialized)
            return;
        _initialized = true;
        _powered = StartPowered;
        foreach (RadioStation station in Stations)
        {
            int count = station.Tracks.Count;
            int track = count > 0 ? Random.Shared.Next(count) : 0;
            _states.Add(new StationState { Track = track, Next = ChooseNext(count, track) });
        }
        PreloadActiveStation();
    }

    private void PreloadActiveStation()
    {
        if (_active < 0 || _active >= Stations.Count || _active >= _states.Count)
            return;
        int track = _states[_active].Track;
        if (track >= 0 && track < Stations[_active].Tracks.Count)
            Audio.Preload(Stations[_active].Tracks[track].Clip);
    }

    private static int ChooseNext(int count, int current)
    {
        if (count < 2)
            return count == 0 ? -1 : 0;
        int next = Random.Shared.Next(count - 1);
        return next >= current ? next + 1 : next;
    }

    public override void OnUpdate()
    {
        Initialize();
        var players = Scene.EnumerateHierarchy().Where(gameObject => gameObject.IsActiveInHierarchy
            && string.Equals(gameObject.Tag, LocalPlayerTag, StringComparison.Ordinal)).ToArray();
        var present = players.Select(player => player.Id).ToHashSet();
        foreach (Guid id in _players.Keys.Where(id => !present.Contains(id)).ToArray())
            RemovePlayer(id);
        foreach (GameObject player in players)
        {
            if (_players.ContainsKey(player.Id))
                continue;
            GameObject audioObject = CreateChild("Radio Audio");
            AudioSource source = audioObject.AddComponent<AudioSource>();
            source.BlendMode = AudioBlendMode.TwoD;
            source.SpatialBlend = 0f;
            source.MixerId = Audio.FindMixer("Music")?.Id ?? Guid.Empty;
            source.PlayOnAwake = false;
            source.Volume = 0f;
            _players.Add(player.Id, new LocalAudio { Owner = audioObject, Source = source });
        }
        float deltaTime = MathF.Max(Time.UnscaledDeltaTime, 0f);
        bool activeReady = _active >= 0 && _active < Stations.Count && _active < _states.Count
            && _states[_active].Track >= 0 && _states[_active].Track < Stations[_active].Tracks.Count
            && Audio.GetClipDuration(Stations[_active].Tracks[_states[_active].Track].Clip) is > 0f;
        for (int index = 0; index < _states.Count; index++)
        {
            if (index != _active && (!activeReady || !BackgroundStations && !AdvanceAllStations))
                continue;
            StationState station = _states[index];
            List<RadioTrack> stationTracks = Stations[index].Tracks;
            if (station.Track < 0 || station.Track >= stationTracks.Count)
                continue;
            if (Audio.GetClipDuration(stationTracks[station.Track].Clip) is not { } duration || duration <= 0f)
                continue;
            station.Position += deltaTime;
            for (int advances = 0; advances < 16 && station.Position >= duration; advances++)
            {
                float overflow = station.Position - duration;
                Advance(index);
                station.Position = overflow;
                if (Audio.GetClipDuration(stationTracks[station.Track].Clip) is not { } nextDuration || nextDuration <= 0f)
                    break;
                duration = nextDuration;
            }
            if (station.Next >= 0 && station.Next < stationTracks.Count)
                Audio.Preload(stationTracks[station.Next].Clip);
        }
        if (_states.Count == 0 || _active >= Stations.Count)
            return;
        StationState state = _states[_active];
        List<RadioTrack> tracks = Stations[_active].Tracks;
        if (state.Track < 0 || state.Track >= tracks.Count)
            return;
        string clip = tracks[state.Track].Clip;
        foreach (LocalAudio local in _players.Values)
        {
            AudioSource source = local.Source;
            source.Volume = _powered ? Volume : 0f;
            if (!string.Equals(source.Clip, clip, StringComparison.Ordinal))
            {
                source.Clip = clip;
                if (!string.IsNullOrWhiteSpace(clip))
                {
                    source.Play();
                    source.Seek(state.Position);
                }
            }
            if (source.IsPlaying && !source.IsLoading && MathF.Abs(source.PlaybackTime - state.Position) > 1f)
            {
                source.Seek(state.Position);
            }
        }
    }

    public void SelectStation(int station)
    {
        Initialize();
        if (station >= 0 && station < Stations.Count)
        {
            _active = station;
            PreloadActiveStation();
        }
    }

    public void TogglePower()
    {
        Initialize();
        _powered = !_powered;
    }

    private void Advance(int station)
    {
        StationState state = _states[station];
        int count = Stations[station].Tracks.Count;
        state.Track = state.Next >= 0 ? state.Next : 0;
        state.Next = ChooseNext(count, state.Track);
        state.Position = 0f;
        if (station == _active)
            foreach (LocalAudio local in _players.Values)
            {
                local.Source.Stop();
                local.Source.Clip = string.Empty;
            }
    }

    public int GetTrack(int station) => station >= 0 && station < _states.Count ? _states[station].Track : 0;
    public int GetNext(int station) => station >= 0 && station < _states.Count ? _states[station].Next : -1;
    public float GetPosition(int station) => station >= 0 && station < _states.Count ? _states[station].Position : 0f;

    public void ApplyState(int active, bool powered, int[] tracks, int[] next, float[] positions)
    {
        Initialize();
        if (active < 0 || active >= _states.Count || !ApplyStationStates(tracks, next, positions))
            return;
        _active = active;
        _powered = powered;
        PreloadActiveStation();
    }

    public bool ApplyStationStates(int[] tracks, int[] next, float[] positions)
    {
        Initialize();
        if (tracks.Length != _states.Count || next.Length != _states.Count || positions.Length != _states.Count)
            return false;
        for (int i = 0; i < _states.Count; i++)
        {
            int count = Stations[i].Tracks.Count;
            if ((count == 0 ? tracks[i] != 0 || next[i] != -1 : tracks[i] < 0 || tracks[i] >= count || next[i] < 0 || next[i] >= count)
                || !float.IsFinite(positions[i]) || positions[i] < 0f)
                return false;
        }
        for (int i = 0; i < _states.Count; i++)
        {
            _states[i].Track = tracks[i];
            _states[i].Next = next[i];
            _states[i].Position = positions[i];
        }
        return true;
    }

    private void RemovePlayer(Guid id)
    {
        if (!_players.Remove(id, out LocalAudio? local))
            return;
        local.Source.Stop();
        local.Owner.Destroy();
    }

    public override void OnDisable()
    {
        foreach (LocalAudio local in _players.Values)
        {
            local.Source.Mute = true;
            local.Source.Pause();
        }
    }

    public override void OnEnable()
    {
        foreach (LocalAudio local in _players.Values)
        {
            local.Source.Mute = false;
            local.Source.Resume();
        }
    }

    public override void OnDestroy()
    {
        foreach (Guid id in _players.Keys.ToArray())
            RemovePlayer(id);
    }
}
