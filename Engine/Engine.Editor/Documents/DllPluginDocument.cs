using Engine.Assets;
using Engine.Editor.Commands;
using ImGuiNET;

namespace Engine.Editor.Documents;

internal sealed class DllPluginDocument : IEditorObject
{
    private static readonly string[] Targets = ["win-x64", "linux-x64", "osx-arm64"];
    private readonly string _path;
    private readonly DllPluginSettings _settings;
    public string Title => Path.GetFileName(_path);
    public CommandHistory History { get; } = new();

    public DllPluginDocument(string path)
    {
        _path = path;
        _settings = DllPluginSettings.Load(path);
    }

    public void Save() => _settings.Save(_path);

    public void DrawInspector(EditorContext context)
    {
        ImGui.TextUnformatted(Title);
        bool enabled = _settings.Enabled;
        if (ImGui.Checkbox("Enabled", ref enabled))
        {
            _settings.Enabled = enabled;
            Save();
        }
        var platforms = _settings.Platforms ?? [];
        bool all = platforms.Length == 0;
        if (ImGui.Checkbox("All platforms", ref all))
        {
            _settings.Platforms = all ? [] : Targets.ToArray();
            Save();
            platforms = _settings.Platforms;
        }
        ImGui.BeginDisabled(all);
        foreach (string target in Targets)
        {
            bool selected = platforms.Contains(target, StringComparer.OrdinalIgnoreCase);
            if (ImGui.Checkbox(target, ref selected))
            {
                var updated = platforms.Where(value => !string.Equals(value, target, StringComparison.OrdinalIgnoreCase)).ToList();
                if (selected) updated.Add(target);
                if (updated.Count > 0)
                {
                    _settings.Platforms = updated.ToArray();
                    platforms = _settings.Platforms;
                    Save();
                }
            }
        }
        ImGui.EndDisabled();
        if (!all) ImGui.TextDisabled("Select at least one platform.");
    }
}
