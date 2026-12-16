using Engine.Audio;
using Engine.Mathematics;

namespace Engine.Tests.Audio;

internal sealed class FakeVoice
{
    public uint Buffer;
    public bool Loop;
    public float Gain = 1f;
    public float Pitch = 1f;
    public Vector3 Position;
    public Vector3 Velocity;
    public bool Relative;
    public AudioPlaybackState State;
    public float Seconds;
}

internal sealed class FakeAudioBackend : IAudioBackend
{
    private uint _nextBuffer = 100;
    private uint _nextSource = 1000;

    public bool IsAvailable { get; set; } = true;

    public string DeviceName => "Fake OpenAL";

    public Dictionary<uint, FakeVoice> Voices { get; } = [];

    public HashSet<uint> Buffers { get; } = [];

    public List<(uint Buffer, AudioClip Clip)> Uploads { get; } = [];

    public int ListenerUpdates { get; private set; }

    public Vector3 ListenerPosition { get; private set; }

    public Vector3 ListenerForward { get; private set; }

    public Vector3 ListenerUp { get; private set; }

    public Vector3 ListenerVelocity { get; private set; }

    public float ListenerGain { get; private set; }

    public bool Disposed { get; private set; }

    public uint CreateBuffer()
    {
        uint buffer = _nextBuffer++;
        Buffers.Add(buffer);
        return buffer;
    }

    public void DeleteBuffer(uint buffer) => Buffers.Remove(buffer);

    public void UploadBuffer(uint buffer, AudioClip clip) => Uploads.Add((buffer, clip));

    public uint CreateSource()
    {
        uint source = _nextSource++;
        Voices[source] = new FakeVoice();
        return source;
    }

    public void DeleteSource(uint source) => Voices.Remove(source);

    public void BindBuffer(uint source, uint buffer)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Buffer = buffer;
    }

    public void UnbindBuffer(uint source)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Buffer = 0;
    }

    public void QueueBuffer(uint source, uint buffer, AudioClip clip)
    {
        UploadBuffer(buffer, clip);
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Buffer = buffer;
    }

    public uint[] UnqueueProcessed(uint source, int count) => [];

    public int GetProcessedBufferCount(uint source) => 0;

    public int GetQueuedBufferCount(uint source) => 0;

    public void ClearQueuedBuffers(uint source) => UnbindBuffer(source);

    public void SetLooping(uint source, bool looping)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Loop = looping;
    }

    public void SetGain(uint source, float gain)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Gain = gain;
    }

    public void SetPitch(uint source, float pitch)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Pitch = pitch;
    }

    public void SetPosition(uint source, Vector3 position)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Position = position;
    }

    public void SetVelocity(uint source, Vector3 velocity)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Velocity = velocity;
    }

    public void SetRelative(uint source, bool relative)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Relative = relative;
    }

    public void Play(uint source)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.State = AudioPlaybackState.Playing;
    }

    public void Pause(uint source)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice) && voice.State == AudioPlaybackState.Playing)
            voice.State = AudioPlaybackState.Paused;
    }

    public void Stop(uint source)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
        {
            voice.State = AudioPlaybackState.Stopped;
            voice.Seconds = 0f;
        }
    }

    public void Rewind(uint source)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Seconds = 0f;
    }

    public AudioPlaybackState GetState(uint source) =>
        Voices.TryGetValue(source, out FakeVoice? voice) ? voice.State : AudioPlaybackState.Stopped;

    public float GetPlaybackSeconds(uint source) =>
        Voices.TryGetValue(source, out FakeVoice? voice) ? voice.Seconds : 0f;

    public void SetPlaybackSeconds(uint source, float seconds)
    {
        if (Voices.TryGetValue(source, out FakeVoice? voice))
            voice.Seconds = seconds;
    }

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up, Vector3 velocity, float gain)
    {
        ListenerUpdates++;
        ListenerPosition = position;
        ListenerForward = forward;
        ListenerUp = up;
        ListenerVelocity = velocity;
        ListenerGain = gain;
    }

    public string? TakeError() => null;

    public void Dispose() => Disposed = true;
}
