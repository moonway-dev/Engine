namespace Engine.Scene;

using System.Text.Json;

public abstract class ScriptBase : Component
{
    public string Script { get; set; } = string.Empty;
}

[InspectorCategory("Scripts", Order = 70)]
public class Script : ScriptBase
{
    public override bool AllowMultiplePerObject => true;

    public object? Instance { get; internal set; }

    public bool HasInstance => Instance is not null;

    internal Dictionary<string, JsonElement>? PendingProperties { get; set; }
    internal Dictionary<string, SceneReferenceKind>? PendingReferenceKinds { get; set; }

    protected internal override void OnAttach()
    {
        if (Instance is null)
            ScriptHost.AttachInstance(this);
    }

    protected internal override void OnDetach()
    {
        ScriptHost.DetachInstance(this);
    }

    public void RecreateInstance()
    {
        ScriptHost.DetachInstance(this);
        if (string.IsNullOrWhiteSpace(Script))
            return;
        ScriptHost.AttachInstance(this);
        ApplyPending();
    }

    internal bool EnsureInstance()
    {
        if (Instance is not null)
            return true;
        if (string.IsNullOrWhiteSpace(Script))
            return false;
        ScriptHost.AttachInstance(this);
        return Instance is not null;
    }

    internal void ApplyPending()
    {
        if (PendingProperties is null || Instance is null)
            return;
        SceneSerializer.ApplyInstanceProperties(Instance, PendingProperties, Owner?.Scene);
        PendingProperties = null;
        PendingReferenceKinds = null;
    }
}
