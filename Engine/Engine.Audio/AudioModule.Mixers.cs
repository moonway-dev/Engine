using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.Scripting;

namespace Engine.Audio;

public sealed partial class AudioModule
{
    private const string MixersProperty = "AudioMixers";
    private static readonly JsonSerializerOptions MixerJsonOptions = new() { WriteIndented = true };
    private readonly Dictionary<Guid, AudioMixer> _mixers = [];

    public IEnumerable<AudioMixer> Mixers => _mixers.Values;

    public AudioMixer? FindMixer(Guid id) => _mixers.GetValueOrDefault(id);

    public AudioMixer? FindMixer(string name) =>
        _mixers.Values.FirstOrDefault(mixer => string.Equals(mixer.Name, name, StringComparison.OrdinalIgnoreCase));

    public void SetProjectRoot(string projectRoot)
    {
        string root = Path.GetFullPath(projectRoot);
        if (string.Equals(root, _projectRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return;
        StopAll();
        _projectRoot = root;
        LoadMixers();
    }

    public void AttachProject(Engine.Scene.Scene scene, string projectRoot, IEnumerable<AudioMixer> mixers)
    {
        string root = Path.GetFullPath(projectRoot);
        AttachScene(scene);
        _projectRoot = root;
        _mixers.Clear();
        AddMixers(mixers);
    }

    public void CreateMixer(string name, string? projectPath = null)
    {
        name = name.Trim();
        if (name.Length == 0)
            throw new ArgumentException("Enter a mixer name.");
        if (FindMixer(name) is not null)
            throw new ArgumentException("A mixer with that name already exists.");
        AudioMixer mixer = new(Guid.NewGuid(), name);
        WriteMixers(_mixers.Values.Append(mixer), projectPath);
        _mixers.Add(mixer.Id, mixer);
    }

    public void SaveMixers(string? projectPath = null) => WriteMixers(_mixers.Values, projectPath);

    private void WriteMixers(IEnumerable<AudioMixer> mixers, string? projectPath)
    {
        string path = projectPath ?? ProjectFilePath.Resolve(_projectRoot);
        JsonObject project = File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("Invalid project settings.")
            : new JsonObject();
        project[MixersProperty] = JsonSerializer.SerializeToNode(mixers.ToArray(), AudioMixerJsonContext.Default.AudioMixerArray);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, project.ToJsonString(MixerJsonOptions));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private void LoadMixers()
    {
        _mixers.Clear();
        try
        {
            string? json = VirtualFileSystem.TryReadAllText(ProjectFilePath.Resolve(_projectRoot));
            if (json is null)
                return;
            using JsonDocument project = JsonDocument.Parse(json);
            if (project.RootElement.ValueKind != JsonValueKind.Object
                || !project.RootElement.TryGetProperty(MixersProperty, out JsonElement settings))
                return;
            AddMixers(settings.Deserialize(AudioMixerJsonContext.Default.AudioMixerArray) ?? []);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _log?.Warning($"Could not load audio mixers: {exception.Message}");
        }
    }

    private void AddMixers(IEnumerable<AudioMixer?> mixers)
    {
        foreach (AudioMixer? mixer in mixers)
        {
            if (mixer is not null && mixer.Id != Guid.Empty && !string.IsNullOrWhiteSpace(mixer.Name)
                && FindMixer(mixer.Name) is null)
                _mixers.TryAdd(mixer.Id, mixer);
        }
    }
}
