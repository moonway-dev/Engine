namespace Engine.Scene;

public enum SceneChangeKind
{
    ObjectAdded,
    ObjectRemoved,
    ComponentAdded,
    ComponentRemoved,
    ObjectActiveChanged,
    ComponentEnabledChanged,
    ParentChanged,
    TransformChanged,
    ComponentChanged,
}

public readonly record struct SceneChange(
    long Version,
    SceneChangeKind Kind,
    GameObject? GameObject,
    Component? Component);
