namespace Engine.Scene;

[AttributeUsage(AttributeTargets.Field, Inherited = true)]
public sealed class RollbackStateAttribute : Attribute;

public interface IRollbackParticipant
{
    byte[] CaptureRollbackState();
    void RestoreRollbackState(ReadOnlySpan<byte> state);
}
