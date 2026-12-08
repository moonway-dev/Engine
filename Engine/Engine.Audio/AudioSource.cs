using System.Linq;
using Engine.Scene;

namespace Engine.Audio;

public enum AudioBlendMode
{
    [InspectorLabel("2D")]
    TwoD,
    [InspectorLabel("3D")]
    ThreeD,
}

[InspectorTooltip("Plays a WAV or OGG asset from the project. Positional playback uses the object transform and the active AudioListener.")]
[InspectorCategory("Audio", Order = 50)]
public sealed class AudioSource : Component
{
    [InspectorTooltip("Audio file path relative to the project folder. Drag a .wav, .ogg, .mp3, .flac or .aiff asset from the project browser here.")]
    [InspectorAssetDrop("Audio")]
    public string Clip { get; set; } = string.Empty;

    [InspectorTooltip("2D ignores listener distance and direction; 3D uses the source position and spatial settings.")]
    public AudioBlendMode BlendMode { get; set; } = AudioBlendMode.ThreeD;

    [InspectorGroup("Playback")]
    [InspectorRange(0f, 1f)]
    [InspectorTooltip("Playback volume.")]
    public float Volume { get; set; } = 1f;

    [InspectorGroup("Playback")]
    [InspectorLabel("Audio Mixer")]
    [InspectorTooltip("Mixer that scales this source's volume.")]
    public Guid MixerId { get; set; }

    [InspectorGroup("Playback")]
    [InspectorRange(0.1f, 4f)]
    [InspectorTooltip("Playback speed. Higher values raise the pitch.")]
    public float Pitch { get; set; } = 1f;

    [InspectorGroup("Playback")]
    [InspectorTooltip("Restart the clip when it reaches the end.")]
    public bool Loop { get; set; }

    [InspectorGroup("Playback")]
    [InspectorTooltip("Start playing when the simulation begins.")]
    public bool PlayOnAwake { get; set; } = true;

    [InspectorGroup("Playback")]
    [InspectorTooltip("Silence this source without stopping it.")]
    public bool Mute { get; set; }

    [InspectorGroup("Playback")]
    [InspectorTooltip("Decode the clip in the background as soon as the scene loads. Play waits for the decode instead of stalling the frame.")]
    public bool Preload { get; set; } = true;

    [InspectorGroup("3D")]
    [InspectorRange(0f, 1f)]
    [InspectorTooltip("0 plays as a flat stereo sound, 1 attenuates by distance from the listener.")]
    public float SpatialBlend { get; set; } = 1f;

    [InspectorGroup("3D")]
    [InspectorRange(0.01f, 1000f)]
    [InspectorTooltip("Distance at which attenuation starts.")]
    public float MinDistance { get; set; } = 1f;

    [InspectorGroup("3D")]
    [InspectorRange(0.01f, 5000f)]
    [InspectorTooltip("Distance at which the spatial portion of the sound becomes inaudible.")]
    public float MaxDistance { get; set; } = 50f;

    [InspectorGroup("3D")]
    [InspectorTooltip("Curve used between Min Distance and Max Distance.")]
    public AudioRolloffMode RolloffMode { get; set; } = AudioRolloffMode.Inverse;

    [InspectorGroup("3D")]
    [InspectorRange(0f, 10f)]
    [InspectorTooltip("Strength of the rolloff curve.")]
    public float RolloffFactor { get; set; } = 1f;

    [InspectorGroup("Playback")]
    [InspectorRange(1, 2)]
    public int ProceduralChannels { get; set; } = 1;

    [InspectorGroup("Playback")]
    [InspectorRange(8000, 192000)]
    public int ProceduralSampleRate { get; set; } = 44100;

    [InspectorGroup("Playback")]
    [InspectorRange(64, 8192)]
    public int ProceduralChunkFrames { get; set; } = 512;

    [SceneIgnore]
    [InspectorHidden]
    public IEnumerable<IAudioFilterRead> AudioFilters =>
        Owner.Components.OfType<Script>()
            .Where(component => component.Enabled && component.IsActiveInHierarchy)
            .Select(component => component.Instance)
            .OfType<IAudioFilterRead>();

    [SceneIgnore]
    [InspectorHidden]
    public bool HasAudioFilterRead => AudioFilters.Any();

    [SceneIgnore]
    [InspectorHidden]
    public bool IsPlaying { get; internal set; }

    [SceneIgnore]
    [InspectorHidden]
    public bool IsLoading { get; internal set; }

    [SceneIgnore]
    [InspectorHidden]
    public bool IsPaused { get; internal set; }

    [SceneIgnore]
    [InspectorHidden]
    public float PlaybackTime { get; internal set; }

    [SceneIgnore]
    [InspectorHidden]
    internal AudioModule? Module { get; set; }

    [SceneIgnore]
    [InspectorHidden]
    internal bool PlayRequested { get; set; }

    [SceneIgnore]
    [InspectorHidden]
    internal float? PendingSeek { get; set; }

    public void Play()
    {
        PendingSeek = null;
        PlayRequested = true;
        Module?.Play(this);
    }

    public void Stop()
    {
        PendingSeek = null;
        PlayRequested = false;
        Module?.Stop(this);
        if (Module is null)
        {
            IsPlaying = false;
            IsPaused = false;
            PlaybackTime = 0f;
        }
    }

    public void Pause()
    {
        Module?.Pause(this);
        if (Module is null)
            IsPaused = IsPlaying;
    }

    public void Resume()
    {
        Module?.Resume(this);
        if (Module is null)
            IsPaused = false;
    }

    public void Seek(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0f)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        PendingSeek = seconds;
        if (Module is { } module)
            module.Seek(this);
        else
            PlaybackTime = seconds;
    }
}
