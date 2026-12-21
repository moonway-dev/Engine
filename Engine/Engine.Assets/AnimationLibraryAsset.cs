using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Animation;

namespace Engine.Assets;

public sealed class AnimationClipEntry
{
    public string Name { get; set; } = string.Empty;

    public string Clip { get; set; } = string.Empty;

    public AnimationClipEntry Clone() => new()
    {
        Name = Name,
        Clip = Clip,
    };
}

public sealed class AnimationLibraryLayer
{
    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public float Weight { get; set; } = 1f;

    public AnimationLayerBlendMode BlendMode { get; set; }

    public string[] MaskJoints { get; set; } = [];

    public AnimationGraph? Graph { get; set; }

    public AnimationLibraryLayer Clone() => new()
    {
        Name = Name,
        Enabled = Enabled,
        Weight = Weight,
        BlendMode = BlendMode,
        MaskJoints = [.. MaskJoints],
        Graph = Graph?.Clone(),
    };
}

public sealed class AnimationLibraryAsset
{
    public int Version { get; set; } = 1;

    public string Name { get; set; } = string.Empty;

    public AnimationClipEntry[] Clips { get; set; } = [];

    public AnimationGraph? Graph { get; set; }

    public AnimationLibraryLayer[] Layers { get; set; } = [];

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        IncludeFields = true,
        IgnoreReadOnlyProperties = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters =
        {
            new JsonStringEnumConverter<KeyInterpolation>(),
            new JsonStringEnumConverter<AnimationTrackType>(),
            new JsonStringEnumConverter<AnimationInterpolationType>(),
            new JsonStringEnumConverter<AnimationUpdateMode>(),
            new JsonStringEnumConverter<AnimationLoopMode>(),
            new JsonStringEnumConverter<AnimationGraphNodeType>(),
            new JsonStringEnumConverter<AnimationCallbackModeProcess>(),
            new JsonStringEnumConverter<AnimationLayerBlendMode>(),
            new JsonStringEnumConverter<AnimationNodeOneShotFadeMode>(),
            new JsonStringEnumConverter<AnimationNodeStateMachineSwitchMode>(),
            new JsonStringEnumConverter<AnimationNodeStateMachineAdvanceMode>(),
            new JsonStringEnumConverter<AnimationBlendSpace2DBlendMode>(),
            new RoundedFloatConverter(),
        },
    };

    public AnimationLibraryAsset Clone() => new()
    {
        Version = Version,
        Name = Name,
        Clips = [.. Clips.Select(clip => clip.Clone())],
        Graph = Graph?.Clone(),
        Layers = [.. Layers.Select(layer => layer.Clone())],
    };

    public int FindClip(string name)
    {
        for (int index = 0; index < Clips.Length; index++)
        {
            if (string.Equals(Clips[index].Name, name, StringComparison.Ordinal))
                return index;
        }
        return -1;
    }

    public bool HasClip(string name) => FindClip(name) >= 0;

    public AnimationLibraryLayer AddLayer(string name)
    {
        if (string.IsNullOrEmpty(name))
            throw new ArgumentException("Animation library layer needs a name.", nameof(name));
        AnimationLibraryLayer layer = new() { Name = name };
        Layers = [.. Layers, layer];
        return layer;
    }

    public bool AddClip(string name, string clip)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(clip) || HasClip(name))
            return false;
        Clips = [.. Clips, new AnimationClipEntry { Name = name, Clip = clip }];
        return true;
    }

    public bool RenameClip(string name, string newName)
    {
        int index = FindClip(name);
        if (index < 0 || string.IsNullOrEmpty(newName) || HasClip(newName))
            return false;
        Clips[index].Name = newName;
        return true;
    }

    public bool RemoveClip(string name)
    {
        int index = FindClip(name);
        if (index < 0)
            return false;
        List<AnimationClipEntry> clips = [.. Clips];
        clips.RemoveAt(index);
        Clips = [.. clips];
        return true;
    }

    public void Validate()
    {
        if (Version <= 0)
            throw new InvalidDataException("Animation library version must be positive.");
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (AnimationClipEntry clip in Clips)
        {
            if (string.IsNullOrWhiteSpace(clip.Name))
                throw new InvalidDataException("Animation library clip entries need a name.");
            if (string.IsNullOrWhiteSpace(clip.Clip))
                throw new InvalidDataException($"Animation library clip '{clip.Name}' has no asset path.");
            if (!names.Add(clip.Name))
                throw new InvalidDataException($"Animation library has duplicate clip '{clip.Name}'.");
        }
        if (Graph is { } graph)
        {
            string error = graph.Validate();
            if (!string.IsNullOrEmpty(error))
                throw new InvalidDataException(error);
        }
        HashSet<string> layerNames = new(StringComparer.Ordinal);
        foreach (AnimationLibraryLayer layer in Layers)
        {
            if (string.IsNullOrWhiteSpace(layer.Name))
                throw new InvalidDataException("Animation library layers need a name.");
            if (!layerNames.Add(layer.Name))
                throw new InvalidDataException($"Animation library has duplicate layer '{layer.Name}'.");
            if (!float.IsFinite(layer.Weight) || layer.Weight < 0f)
                throw new InvalidDataException($"Animation library layer '{layer.Name}' needs a weight between zero and one.");
            if (layer.Graph is { } layerGraph)
            {
                string error = layerGraph.Validate();
                if (!string.IsNullOrEmpty(error))
                    throw new InvalidDataException(error);
            }
        }
    }
}
