using System.Runtime.CompilerServices;
using Engine.Assets;
using Engine.Rendering;
using Engine.Scene;
using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using ImGuiNET;
using Vector2 = System.Numerics.Vector2;

namespace Engine.Editor.Inspection;

internal static partial class TerrainInspector
{
    private sealed class BrushState
    {
        internal string ImportPath = string.Empty;
        internal string Search = string.Empty;
        internal string[] Textures = [];
        internal TerrainBrushMask? Mask;
        internal AssetReference Texture;
        internal (long Length, long LastWriteTicks)? Stamp;
        internal string? Error;
    }

    private static readonly ConditionalWeakTable<EditorContext, BrushState> States = new();
    private static readonly string[] ToolNames = ["Raise / Lower", "Smooth", "Set Height", "Paint Texture", "Paint Foliage"];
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
        DrawData(context, terrain);
        if (ImGui.BeginTabBar("TerrainTabs"))
        {
            if (ImGui.BeginTabItem("Paint"))
            {
                ImGui.BeginDisabled(context.Document.IsPlaying || terrain.Data is null || terrain.HeightDataAsset.IsEmpty);
                DrawTools(context, terrain);
                ImGui.EndDisabled();
                if (terrain.Data is null || terrain.HeightDataAsset.IsEmpty)
                    ImGui.TextWrapped("Create or assign terrain data to start painting.");
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Settings"))
            {
                DrawProperties(context, terrain, "Size", nameof(Terrain.SizeX), nameof(Terrain.SizeZ), nameof(Terrain.HeightScale));
                DrawProperties(context, terrain, "Rendering", nameof(Terrain.ChunkResolution), nameof(Terrain.LodCount), nameof(Terrain.MaximumPixelError), nameof(Terrain.TextureResolution));
                DrawProperties(context, terrain, "Surface", nameof(Terrain.MicroHeightBlend), nameof(Terrain.TriplanarBlend), nameof(Terrain.TilingVariation));
                DrawProperties(context, terrain, "Slope", nameof(Terrain.AutoTextureBySlope), nameof(Terrain.AutoTextureSlopeStart), nameof(Terrain.AutoTextureSlopeEnd), nameof(Terrain.AutoTextureSlopeLayer));
                DrawProperties(context, terrain, "Tiles", nameof(Terrain.TileGroup), nameof(Terrain.StreamingDistance), nameof(Terrain.ResidentWeightBlockLimit));
                DrawProperties(context, terrain, "Displacement", nameof(Terrain.DisplacementScale));
                ImGui.BeginDisabled(terrain.Data is null || terrain.HeightDataAsset.IsEmpty || context.Document.IsPlaying);
                if (ImGui.Button("Apply layer height maps"))
                    InspectorEditing.TryMaterialAction(context, () => context.Document.Execute(new TerrainDisplacementCommand(context, terrain), false));
                ImGui.EndDisabled();
                ImGui.SeparatorText("Automatic texture by height");
                ComponentPropertyInspector.DrawProperty(context, terrain, typeof(Terrain).GetProperty(nameof(Terrain.AutoTextureByHeight))!);
                if (terrain.AutoTextureByHeight)
                {
                    DrawProperties(context, terrain, "Height transitions", nameof(Terrain.AutoTextureStartHeight), nameof(Terrain.AutoTextureHeightInterval), nameof(Terrain.AutoTextureBlendDistance));
                    ImGui.TextWrapped("Layers follow terrain height in order. The interval sets the height between layers; blend distance softens each transition.");
                }
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.PopID();
        return true;
    }

    private static void DrawData(EditorContext context, Terrain terrain)
    {
        ComponentPropertyInspector.DrawProperty(context, terrain, typeof(Terrain).GetProperty(nameof(Terrain.HeightDataAsset))!);
        if (terrain.Data is { } data)
            ImGui.TextDisabled($"Heightmap: {data.Width} x {data.Depth} | Weights: {data.AlphamapWidth} x {data.AlphamapDepth} | Layers: {data.WeightLayerCount}");
        if (terrain.Data is { } resident)
            ImGui.TextDisabled($"Weight blocks: {resident.ResidentWeightBlocks} | Resident: {resident.ResidentWeightBytes / 1048576f:F2} MiB | Compressed: {resident.CompressedWeightBytes / 1048576f:F2} MiB");
        if (!terrain.HeightDataAsset.IsEmpty)
            return;
        DrawProperties(context, terrain, "New heightmap", nameof(Terrain.Width), nameof(Terrain.Depth));
        if (!ImGui.Button("Create Terrain Data", new Vector2(-1f, 0f)))
            return;
        InspectorEditing.TryMaterialAction(context, () =>
        {
            TerrainData data = new(terrain.Width, terrain.Depth);
            string directory = Path.Combine(context.Materials.Catalog.RootDirectory, "Terrain");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"terrain-{Guid.NewGuid():N}.terrain");
            using (FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                data.Save(stream);
            AssetReference reference = context.Materials.GetReference(path);
            InspectorEditing.SetComponentProperty(context, terrain.Id, nameof(Terrain.HeightDataAsset),
                component => ((Terrain)component).HeightDataAsset,
                (component, value) => ((Terrain)component).HeightDataAsset = value, reference, false);
        });
    }

    private static void DrawTools(EditorContext context, Terrain terrain)
    {
        if (terrain.AutoTextureByHeight && TerrainSculptTool.Brush == TerrainBrush.Paint)
            ImGui.TextWrapped("Texture painting is disabled while automatic height layers are enabled.");
        ImGui.BeginDisabled(terrain.AutoTextureByHeight && TerrainSculptTool.Brush == TerrainBrush.Paint);
        ImGui.Checkbox("Enable painting", ref TerrainSculptTool.Enabled);
        ImGui.EndDisabled();
        InspectorEditing.PrepareField("Tool");
        int tool = (int)TerrainSculptTool.Brush;
        if (ImGui.Combo("##tool", ref tool, ToolNames, ToolNames.Length))
            TerrainSculptTool.Brush = (TerrainBrush)tool;
        if (TerrainSculptTool.Brush == TerrainBrush.Paint)
            DrawLayers(context, terrain);
        if (TerrainSculptTool.Brush == TerrainBrush.Foliage && terrain.Data is not null)
            DrawFoliage(context, terrain);
        if (TerrainSculptTool.Brush == TerrainBrush.Flatten)
        {
            InspectorEditing.PrepareField("Target height");
            ImGui.DragFloat("##targetHeight", ref TerrainSculptTool.TargetHeight, 0.1f);
            ImGui.Checkbox("Sample height on stroke", ref TerrainSculptTool.SampleHeight);
        }
        ImGui.SeparatorText("Brush");
        InspectorEditing.PrepareField("Shape");
        int preset = (int)TerrainSculptTool.Preset;
        string[] presets = ["Soft circle", "Hard circle", "Custom texture"];
        if (ImGui.Combo("##shape", ref preset, presets, presets.Length))
            TerrainSculptTool.Preset = (TerrainBrushPreset)preset;
        BrushState state = States.GetValue(context, static _ => new BrushState());
        if (TerrainSculptTool.Preset == TerrainBrushPreset.Texture)
            DrawTexture(context, state);
        DrawPreview(context, state);
        InspectorEditing.PrepareField("Brush size");
        float diameter = TerrainSculptTool.Radius * 2f;
        if (ImGui.DragFloat("##size", ref diameter, 0.1f, 0.2f, 2000f, "%.2f"))
            TerrainSculptTool.Radius = Math.Clamp(diameter * 0.5f, 0.1f, 1000f);
        InspectorEditing.PrepareField(TerrainSculptTool.Brush == TerrainBrush.Foliage ? "Density per stamp" : "Opacity");
        ImGui.SliderFloat("##opacity", ref TerrainSculptTool.Strength, 0.001f, 1f);
        InspectorEditing.PrepareField("Rotation");
        ImGui.SliderFloat("##rotation", ref TerrainSculptTool.Rotation, -180f, 180f, "%.0f deg");
        InspectorEditing.PrepareField("Spacing");
        ImGui.SliderFloat("##spacing", ref TerrainSculptTool.Spacing, 0.02f, 1f, "%.2f");
        ImGui.TextDisabled(TerrainSculptTool.Brush switch
        {
            TerrainBrush.Raise => "LMB: raise | RMB: lower | Esc: cancel",
            TerrainBrush.Smooth => "LMB: smooth | Esc: cancel",
            TerrainBrush.Flatten => "LMB: set height | RMB: smooth | Esc: cancel",
            TerrainBrush.Foliage => "LMB: add density | RMB: erase density | Esc: cancel",
            _ => "LMB: paint layer | RMB: erase layer | Esc: cancel",
        });
    }

    private static void DrawLayers(EditorContext context, Terrain terrain)
    {
        ImGui.SeparatorText("Texture layers");
        string[] properties = [nameof(Terrain.BaseMaterial), nameof(Terrain.Layer1Material), nameof(Terrain.Layer2Material), nameof(Terrain.Layer3Material)];
        for (int i = 0; i < properties.Length; i++)
        {
            ImGui.PushID(i);
            if (ImGui.RadioButton(i == 0 ? "Base" : $"Layer {i}", TerrainSculptTool.PaintLayer == i))
                TerrainSculptTool.PaintLayer = i;
            ComponentPropertyInspector.DrawProperty(context, terrain, typeof(Terrain).GetProperty(properties[i])!);
            ImGui.PopID();
        }
        for (int i = 0; i < terrain.AdditionalMaterials.Count; i++)
        {
            ImGui.PushID(i + properties.Length);
            if (ImGui.RadioButton($"Layer {i + properties.Length}", TerrainSculptTool.PaintLayer == i + properties.Length))
                TerrainSculptTool.PaintLayer = i + properties.Length;
            AssetReference reference = terrain.AdditionalMaterials[i];
            string name = reference.IsEmpty ? string.Empty : Path.GetFileName(context.Materials.ResolvePath(reference));
            AssetDragPayload? dropped = AssetDropField.Draw("Material", name, AssetKind.Material);
            if (dropped is { } material)
            {
                List<AssetReference> materials = [.. terrain.AdditionalMaterials];
                materials[i] = context.Materials.GetReference(material.RelativePath);
                SetAdditionalMaterials(context, terrain, materials);
            }
            ImGui.PopID();
        }
        if (ImGui.Button("Add texture layer") && terrain.Data is { } data)
        {
            List<AssetReference> materials = [.. terrain.AdditionalMaterials, default];
            if (data.WeightLayerCount < properties.Length + materials.Count)
                data.ResizeLayers(properties.Length + materials.Count);
            SetAdditionalMaterials(context, terrain, materials);
        }

    }

    private static void SetAdditionalMaterials(EditorContext context, Terrain terrain, List<AssetReference> materials)
    {
        InspectorEditing.SetComponentProperty(context, terrain.Id, nameof(Terrain.AdditionalMaterials),
            component => ((Terrain)component).AdditionalMaterials,
            (component, value) => ((Terrain)component).AdditionalMaterials = value, materials, false);
    }

    private static void DrawTexture(EditorContext context, BrushState state)
    {
        AssetReference reference = TerrainSculptTool.BrushTexture;
        string name = string.Empty;
        if (!reference.IsEmpty)
        {
            try { name = Path.GetFileName(context.Materials.ResolvePath(reference)); }
            catch (Exception exception) when (exception is IOException or ArgumentException) { state.Error = exception.Message; }
        }
        AssetDragPayload? dropped = AssetDropField.Draw("BrushTexture", name, AssetKind.Texture);
        if (dropped is { } texture)
            TerrainSculptTool.BrushTexture = context.Materials.GetReference(texture.RelativePath);
        if (ImGui.Button("Choose texture"))
        {
            state.Textures = AssetCatalog.EnumerateProjectFiles(context.AssetsRoot)
                .Where(path => ProjectBrowserModel.Classify(path) == AssetKind.Texture)
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            ImGui.OpenPopup("BrushTextures");
        }
        ImGui.SameLine();
        if (ImGui.Button("Import brush..."))
            ImGui.OpenPopup("ImportBrush");
        if (ImGui.BeginPopup("BrushTextures"))
        {
            ImGui.InputTextWithHint("##search", "Search textures", ref state.Search, 256);
            ImGui.BeginChild("##textures", new Vector2(320f, 220f));
            foreach (string path in state.Textures)
            {
                string relative = Path.GetRelativePath(context.AssetsRoot, path);
                if (!relative.Contains(state.Search, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (ImGui.Selectable(relative))
                {
                    TerrainSculptTool.BrushTexture = context.Materials.GetReference(path);
                    ImGui.CloseCurrentPopup();
                }
            }
            ImGui.EndChild();
            ImGui.EndPopup();
        }
        if (ImGui.BeginPopup("ImportBrush"))
        {
            ImGui.TextUnformatted("Import a grayscale or RGBA brush image");
            ImGui.SetNextItemWidth(360f);
            ImGui.InputTextWithHint("##path", "Absolute image path", ref state.ImportPath, 2048);
            if (ImGui.Button("Import"))
            {
                try
                {
                    ImageLoader.Load(state.ImportPath);
                    string directory = Path.Combine(context.AssetsRoot, "Terrain", "Brushes");
                    Directory.CreateDirectory(directory);
                    string path = ProjectAssetImporter.Import(state.ImportPath, directory);
                    TerrainSculptTool.BrushTexture = context.Materials.GetReference(path);
                    state.Error = null;
                    ImGui.CloseCurrentPopup();
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    state.Error = exception.Message;
                }
            }
            ImGui.EndPopup();
        }
    }

    private static void DrawPreview(EditorContext context, BrushState state)
    {
        TerrainBrushMask? mask = TerrainSculptTool.Preset == TerrainBrushPreset.Hard ? TerrainBrushMask.Hard : TerrainBrushMask.Soft;
        if (TerrainSculptTool.Preset == TerrainBrushPreset.Texture)
        {
            mask = null;
            if (!TerrainSculptTool.BrushTexture.IsEmpty)
            {
                try
                {
                    var stamp = Engine.Core.VirtualFileSystem.TryGetStamp(context.Materials.ResolvePath(TerrainSculptTool.BrushTexture));
                    if (state.Texture != TerrainSculptTool.BrushTexture || state.Stamp != stamp)
                    {
                        state.Texture = TerrainSculptTool.BrushTexture;
                        state.Stamp = stamp;
                        state.Mask = null;
                        state.Mask = TerrainBrushMask.Load(context, state.Texture);
                        state.Error = null;
                    }
                    mask = state.Mask;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    state.Error = exception.Message;
                }
            }
        }
        Vector2 origin = ImGui.GetCursorScreenPos();
        const int samples = 32;
        const float cell = 3f;
        for (int y = 0; y < samples; y++)
            for (int x = 0; x < samples; x++)
            {
                float value = (mask?.Sample((x + 0.5f) / samples, (y + 0.5f) / samples, TerrainSculptTool.Rotation) ?? 0f)
                    * Math.Clamp(TerrainSculptTool.Strength, 0f, 1f);
                uint color = ImGui.ColorConvertFloat4ToU32(new(value, value, value, 1f));
                Vector2 start = origin + new Vector2(x * cell, y * cell);
                ImGui.GetWindowDrawList().AddRectFilled(start, start + new Vector2(cell), color);
            }
        ImGui.Dummy(new Vector2(samples * cell));
        if (state.Error is { } error)
            ImGui.TextWrapped(error);
    }

    private static void DrawProperties(EditorContext context, Terrain terrain, string title, params string[] names)
    {
        ImGui.SeparatorText(title);
        foreach (string name in names)
            ComponentPropertyInspector.DrawProperty(context, terrain, typeof(Terrain).GetProperty(name)!);
    }
}
