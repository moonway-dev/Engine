using Engine.Rendering;
using Engine.Scene;
using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using ImGuiNET;

namespace Engine.Editor.Inspection;

internal static class TerrainInspector
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        ComponentInspectorHooks.Register<Terrain>(Draw);
    }

    private static bool Draw(EditorContext context, Terrain terrain)
    {
        ImGui.PushID(terrain.Id.ToString("N"));
        if (terrain.HeightDataAsset.IsEmpty && ImGui.Button("Create Terrain Data"))
        {
            try
            {
                string directory = Path.Combine(context.Materials.Catalog.RootDirectory, "Terrain");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, $"terrain-{terrain.Id:N}.terrain");
                using (FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    new TerrainData(terrain.Width, terrain.Depth).Save(stream);
                AssetReference reference = context.Materials.GetReference(path);
                InspectorEditing.SetComponentProperty(context, terrain.Id, nameof(Terrain.HeightDataAsset),
                    component => ((Terrain)component).HeightDataAsset,
                    (component, value) => ((Terrain)component).HeightDataAsset = value, reference, false);
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
            {
                context.Error = exception.Message;
            }
        }
        bool enabled = TerrainSculptTool.Enabled;
        if (ImGui.Checkbox("Sculpt Terrain", ref enabled))
            TerrainSculptTool.Enabled = enabled;
        if (enabled)
        {
            TerrainBrush brush = TerrainSculptTool.Brush;
            if (ImGui.BeginCombo("Brush", brush.ToString()))
            {
                foreach (TerrainBrush value in Enum.GetValues<TerrainBrush>())
                    if (ImGui.Selectable(value.ToString(), value == brush))
                        TerrainSculptTool.Brush = value;
                ImGui.EndCombo();
            }
            if (TerrainSculptTool.Brush == TerrainBrush.Paint)
            {
                AssetReference[] materials = [terrain.BaseMaterial, terrain.Layer1Material, terrain.Layer2Material, terrain.Layer3Material];
                int selected = Math.Clamp(TerrainSculptTool.PaintLayer, 0, materials.Length - 1);
                string label = selected == 0 && materials[0].IsEmpty ? "Base (checker)" : $"Layer {selected}";
                if (ImGui.BeginCombo("Paint material", label))
                {
                    for (int i = 0; i < materials.Length; i++)
                    {
                        string name = i == 0 && materials[i].IsEmpty ? "Base (checker)" : $"Layer {i}: {(materials[i].IsEmpty ? "None" : materials[i].Key)}";
                        if (ImGui.Selectable(name, i == selected))
                            TerrainSculptTool.PaintLayer = i;
                    }
                    ImGui.EndCombo();
                }
            }
            TerrainBrushPreset preset = TerrainSculptTool.Preset;
            if (ImGui.BeginCombo("Brush texture", preset.ToString()))
            {
                foreach (TerrainBrushPreset value in Enum.GetValues<TerrainBrushPreset>())
                    if (ImGui.Selectable(value.ToString(), value == preset))
                        TerrainSculptTool.Preset = value;
                ImGui.EndCombo();
            }
            if (TerrainSculptTool.Preset == TerrainBrushPreset.Texture)
            {
                AssetDragPayload? dropped = AssetDropField.Draw("terrainBrushTexture", TerrainSculptTool.BrushTexture.IsEmpty
                    ? string.Empty : TerrainSculptTool.BrushTexture.Key, AssetKind.Texture);
                if (dropped is { } texture)
                    TerrainSculptTool.BrushTexture = new AssetReference(texture.RelativePath);
            }
            ImGui.SliderFloat("Radius", ref TerrainSculptTool.Radius, 0.1f, 100f);
            ImGui.SliderFloat("Strength", ref TerrainSculptTool.Strength, 0.001f, 1f);
        }
        ImGui.Separator();
        ImGui.PopID();
        return false;
    }
}
