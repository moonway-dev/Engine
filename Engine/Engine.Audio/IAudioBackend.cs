using Engine.Mathematics;

namespace Engine.Audio;

internal enum AudioPlaybackState
{
    Stopped,
    Playing,
    Paused,
}

internal interface IAudioBackend : IDisposable
{
    bool IsAvailable { get; }

    string DeviceName { get; }

    uint CreateBuffer();

    void DeleteBuffer(uint buffer);

    void UploadBuffer(uint buffer, AudioClip clip);

    uint CreateSource();

    void DeleteSource(uint source);

    void BindBuffer(uint source, uint buffer);

    void UnbindBuffer(uint source);

    void QueueBuffer(uint source, uint buffer, AudioClip clip);

    uint[] UnqueueProcessed(uint source, int count);

    int GetProcessedBufferCount(uint source);

    int GetQueuedBufferCount(uint source);

    void ClearQueuedBuffers(uint source);

    void SetLooping(uint source, bool looping);

    void SetGain(uint source, float gain);

    void SetPitch(uint source, float pitch);

    void SetPosition(uint source, Vector3 position);

    void SetVelocity(uint source, Vector3 velocity);

    void SetRelative(uint source, bool relative);

    void Play(uint source);

    void Pause(uint source);

    void Stop(uint source);

    void Rewind(uint source);

    AudioPlaybackState GetState(uint source);

    float GetPlaybackSeconds(uint source);

    void SetPlaybackSeconds(uint source, float seconds);

    void SetListener(Vector3 position, Vector3 forward, Vector3 up, Vector3 velocity, float gain);

    string? TakeError();
}
