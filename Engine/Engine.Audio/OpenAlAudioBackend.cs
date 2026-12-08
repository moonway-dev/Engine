using Engine.Mathematics;
using Silk.NET.OpenAL;

namespace Engine.Audio;

internal sealed unsafe class OpenAlAudioBackend : IAudioBackend
{
    private AL? _al;
    private ALContext? _alc;
    private Device* _device;
    private Context* _context;
    private bool _disposed;

    public OpenAlAudioBackend()
    {
        try
        {
            _al = AL.GetApi();
            _alc = ALContext.GetApi();
            _device = _alc.OpenDevice(null);
            if (_device == null)
            {
                LastError = "no OpenAL playback device is available";
                return;
            }
            _context = _alc.CreateContext(_device, null);
            if (_context == null)
            {
                LastError = "the OpenAL device could not create a context";
                return;
            }
            if (!_alc.MakeContextCurrent(_context))
            {
                LastError = "the OpenAL context could not be activated";
                return;
            }
            _al.DistanceModel(DistanceModel.None);
            _al.DopplerFactor(1f);
            _al.SpeedOfSound(343.3f);
            DeviceName = _alc.GetContextProperty(_device, GetContextString.DeviceSpecifier) ?? "OpenAL";
            IsAvailable = true;
            TakeError();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or TypeInitializationException)
        {
            LastError = exception.Message;
            Dispose();
        }
    }

    public bool IsAvailable { get; private set; }

    public string DeviceName { get; private set; } = "OpenAL";

    public string? LastError { get; private set; }

    public uint CreateBuffer()
    {
        if (!IsAvailable)
            return 0;
        uint buffer = _al!.GenBuffer();
        CaptureError();
        return buffer;
    }

    public void DeleteBuffer(uint buffer)
    {
        if (!IsAvailable || buffer == 0)
            return;
        _al!.DeleteBuffer(buffer);
        CaptureError();
    }

    public void UploadBuffer(uint buffer, AudioClip clip)
    {
        if (!IsAvailable || buffer == 0)
            return;
        BufferFormat format = clip.Format == AudioClipFormat.Mono16 ? BufferFormat.Mono16 : BufferFormat.Stereo16;
        _al!.BufferData(buffer, format, clip.Samples, clip.SampleRate);
        CaptureError();
    }

    public uint CreateSource()
    {
        if (!IsAvailable)
            return 0;
        uint source = _al!.GenSource();
        CaptureError();
        return source;
    }

    public void DeleteSource(uint source)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.DeleteSource(source);
        CaptureError();
    }

    public void BindBuffer(uint source, uint buffer)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SetSourceProperty(source, SourceInteger.Buffer, (int)buffer);
        CaptureError();
    }

    public void UnbindBuffer(uint source)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SetSourceProperty(source, SourceInteger.Buffer, 0);
        CaptureError();
    }

    public void QueueBuffer(uint source, uint buffer, AudioClip clip)
    {
        if (!IsAvailable || source == 0 || buffer == 0)
            return;
        UploadBuffer(buffer, clip);
        _al!.SourceQueueBuffers(source, new[] { buffer });
        CaptureError();
    }

    public uint[] UnqueueProcessed(uint source, int count)
    {
        if (!IsAvailable || source == 0 || count <= 0)
            return [];
        uint[] buffers = new uint[count];
        _al!.SourceUnqueueBuffers(source, buffers);
        CaptureError();
        return buffers;
    }

    public int GetProcessedBufferCount(uint source)
    {
        if (!IsAvailable || source == 0)
            return 0;
        _al!.GetSourceProperty(source, GetSourceInteger.BuffersProcessed, out int processed);
        return processed;
    }

    public int GetQueuedBufferCount(uint source)
    {
        if (!IsAvailable || source == 0)
            return 0;
        _al!.GetSourceProperty(source, GetSourceInteger.BuffersQueued, out int queued);
        return queued;
    }

    public void ClearQueuedBuffers(uint source)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SourceStop(source);
        _al.SetSourceProperty(source, SourceInteger.Buffer, 0);
        CaptureError();
    }

    public void SetLooping(uint source, bool looping)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SetSourceProperty(source, SourceBoolean.Looping, looping);
        CaptureError();
    }

    public void SetGain(uint source, float gain)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SetSourceProperty(source, SourceFloat.Gain, MathF.Max(gain, 0f));
        CaptureError();
    }

    public void SetPitch(uint source, float pitch)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SetSourceProperty(source, SourceFloat.Pitch, MathF.Max(pitch, 0.01f));
        CaptureError();
    }

    public void SetPosition(uint source, Vector3 position)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SetSourceProperty(source, SourceVector3.Position, position.X, position.Y, position.Z);
        CaptureError();
    }

    public void SetVelocity(uint source, Vector3 velocity)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SetSourceProperty(source, SourceVector3.Velocity, velocity.X, velocity.Y, velocity.Z);
        CaptureError();
    }

    public void SetRelative(uint source, bool relative)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SetSourceProperty(source, SourceBoolean.SourceRelative, relative);
        CaptureError();
    }

    public void Play(uint source)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SourcePlay(source);
        CaptureError();
    }

    public void Pause(uint source)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SourcePause(source);
        CaptureError();
    }

    public void Stop(uint source)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SourceStop(source);
        CaptureError();
    }

    public void Rewind(uint source)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SourceRewind(source);
        CaptureError();
    }

    public AudioPlaybackState GetState(uint source)
    {
        if (!IsAvailable || source == 0)
            return AudioPlaybackState.Stopped;
        _al!.GetSourceProperty(source, GetSourceInteger.SourceState, out int state);
        return (SourceState)state switch
        {
            SourceState.Playing => AudioPlaybackState.Playing,
            SourceState.Paused => AudioPlaybackState.Paused,
            _ => AudioPlaybackState.Stopped,
        };
    }

    public float GetPlaybackSeconds(uint source)
    {
        if (!IsAvailable || source == 0)
            return 0f;
        _al!.GetSourceProperty(source, SourceFloat.SecOffset, out float seconds);
        return seconds;
    }

    public void SetPlaybackSeconds(uint source, float seconds)
    {
        if (!IsAvailable || source == 0)
            return;
        _al!.SetSourceProperty(source, SourceFloat.SecOffset, seconds);
        CaptureError();
    }

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up, Vector3 velocity, float gain)
    {
        if (!IsAvailable)
            return;
        _al!.SetListenerProperty(ListenerVector3.Position, position.X, position.Y, position.Z);
        _al.SetListenerProperty(ListenerVector3.Velocity, velocity.X, velocity.Y, velocity.Z);
        _al.SetListenerProperty(ListenerFloat.Gain, MathF.Max(gain, 0f));
        float* orientation = stackalloc float[6];
        orientation[0] = forward.X;
        orientation[1] = forward.Y;
        orientation[2] = forward.Z;
        orientation[3] = up.X;
        orientation[4] = up.Y;
        orientation[5] = up.Z;
        _al.SetListenerProperty(ListenerFloatArray.Orientation, orientation);
        CaptureError();
    }

    public string? TakeError()
    {
        string? error = LastError;
        LastError = null;
        if (!IsAvailable)
            return error;
        string? deviceError = CaptureError();
        return deviceError ?? error;
    }

    private string? CaptureError()
    {
        if (_al is null || !IsAvailable)
            return null;
        AudioError error = _al.GetError();
        return error == AudioError.NoError ? null : error.ToString();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        IsAvailable = false;
        if (_alc is not null)
        {
            if (_context != null)
            {
                _alc.MakeContextCurrent(null);
                _alc.DestroyContext(_context);
                _context = null;
            }
            if (_device != null)
            {
                _alc.CloseDevice(_device);
                _device = null;
            }
        }
        _al?.Dispose();
        _alc?.Dispose();
        _al = null;
        _alc = null;
    }
}
