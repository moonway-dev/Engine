using Engine.Assets;
using Engine.Editor.Commands;
using ImGuiNET;

namespace Engine.Editor.Documents;

internal sealed class PanelSettingsDocument(string path) : IEditorObject
{
    private UiPanelSettings _settings = UiPanelSettings.Load(path);

    public string Title => Path.GetFileName(path) + (History.IsAtSavePoint ? string.Empty : "*");
    public CommandHistory History { get; } = new();

    void IEditorObject.DrawInspector(EditorContext context)
    {
        ImGui.SeparatorText("Panel Settings");
        ImGui.TextDisabled(Path.GetFileName(path));
        UiPanelSettings next = _settings;
        int space = (int)next.Space;
        if (ImGui.Combo("Space", ref space, "Screen Space\0World Space\0"))
            next = next with { Space = (UiPanelSpace)space };
        bool world = next.Space == UiPanelSpace.WorldSpace;
        if (!world)
        {
            int resolution = (int)next.Resolution;
            if (ImGui.Combo("Resolution", ref resolution, "Match Viewport\0Fixed\0"))
                next = next with { Resolution = (UiPanelResolution)resolution };
        }
        if (next.UsesFixedResolution)
        {
            int width = next.Width;
            int height = next.Height;
            bool changed = ImGui.InputInt("Width (px)", ref width, 0);
            changed |= ImGui.InputInt("Height (px)", ref height, 0);
            if (changed)
                next = next with { Width = width, Height = height };
        }
        float scale = next.Scale;
        if (ImGui.DragFloat("Scale", ref scale, 0.01f, 0.25f, 4f, "%.2f"))
            next = next with { Scale = scale };
        if (world)
        {
            float density = next.PixelsPerUnit;
            if (ImGui.DragFloat("Pixels per unit", ref density, 1f, 1f, 10000f, "%.0f"))
                next = next with { PixelsPerUnit = density };
        }
        if (next != _settings)
            History.Execute(new PropertyCommand<UiPanelSettings>("Edit Panel Settings", path, () => _settings, value => _settings = value,
                next.Normalized()), allowMerge: false);
        if (ImGui.Button("Save"))
            Save();
    }

    public void Save()
    {
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write))
                _settings.Write(stream);
            File.Move(temporary, path, overwrite: true);
            History.MarkSavePoint();
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
