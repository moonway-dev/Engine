using System.Runtime.CompilerServices;
using Engine.Editor.Commands;
using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using Engine.Rendering;
using Engine.Scene;
using ImGuiNET;

namespace Engine.Editor.Inspection;

internal static partial class TerrainInspector
{
    private sealed class FoliageEditorState
    {
        public TerrainFoliagePrototype? Original;
        public TerrainFoliagePrototype? Draft;
    }

    private static readonly ConditionalWeakTable<Terrain, FoliageEditorState> FoliageStates = new();

    private static void DrawFoliage(EditorContext context, Terrain terrain)
    {
        TerrainData data = terrain.Data!;
        FoliageEditorState state = FoliageStates.GetValue(terrain, static _ => new());
        ImGui.SeparatorText("Foliage prototypes");
        ImGui.BeginDisabled(terrain.IsEditing || terrain.HeightDataAsset.IsEmpty);
        ImGui.BeginDisabled(data.FoliagePrototypes.Count >= TerrainData.MaxFoliagePrototypes);
        if (ImGui.Button("Add mesh")) Add(TerrainFoliageKind.StaticMesh);
        ImGui.SameLine();
        if (ImGui.Button("Add texture")) Add(TerrainFoliageKind.Texture);
        ImGui.EndDisabled();

        if (data.GetFoliagePrototype(TerrainSculptTool.FoliagePrototype) is null)
            TerrainSculptTool.FoliagePrototype = data.FoliagePrototypes.FirstOrDefault()?.Id ?? Guid.Empty;
        foreach (TerrainFoliagePrototype entry in data.FoliagePrototypes)
        {
            ImGui.PushID(entry.Id.ToString("N"));
            string name = FoliageAssetName(context, entry.Source);
            if (ImGui.RadioButton(string.IsNullOrEmpty(name) ? $"Unassigned {entry.Kind}" : name,
                entry.Id == TerrainSculptTool.FoliagePrototype))
                TerrainSculptTool.FoliagePrototype = entry.Id;
            ImGui.PopID();
        }
        if (data.GetFoliagePrototype(TerrainSculptTool.FoliagePrototype) is { } original)
        {
            if (state.Original != original)
            {
                state.Original = original;
                state.Draft = original;
            }
            TerrainFoliagePrototype value = state.Draft ?? original;
            ImGui.PushID(original.Id.ToString("N"));
            if (value.Kind == TerrainFoliageKind.StaticMesh)
            {
                value = value with { Mesh = Asset("Whole static mesh", value.Mesh, AssetKind.Mesh),
                    Material = Asset("Material (optional)", value.Material, AssetKind.Material) };
                if (!value.Material.IsEmpty && ImGui.SmallButton("Clear material"))
                    value = value with { Material = default };
            }
            else
            {
                value = value with { Texture = Asset("Cutout texture", value.Texture, AssetKind.Texture),
                    Width = Float("Card width", value.Width, 0.001f, 1000f), Height = Float("Card height", value.Height, 0.001f, 1000f) };
                ImGui.TextDisabled("Textures use upright crossed cards.");
            }
            float minScale = Float("Min scale", value.MinScale, 0.001f, 100f);
            value = value with { MinScale = minScale, MaxScale = Float("Max scale", MathF.Max(minScale, value.MaxScale), minScale, 100f),
                RotationRange = Float("Random yaw (degrees)", value.RotationRange, 0f, 360f, 1f),
                AlphaCutoff = Float("Alpha cutoff", value.AlphaCutoff, 0f, 1f),
                DrawDistance = Float("Draw distance", value.DrawDistance, 0.01f, 1000000f, 1f) };
            int density = value.InstancesPerCell, seed = value.Seed;
            InspectorEditing.PrepareField("Max instances / cell");
            if (ImGui.SliderInt("##density", ref density, 1, TerrainData.MaxFoliageInstancesPerCell))
                value = value with { InstancesPerCell = density };
            InspectorEditing.PrepareField("Seed");
            if (ImGui.InputInt("##seed", ref seed))
                value = value with { Seed = seed };
            state.Draft = value;
            ImGui.BeginDisabled(value == original);
            if (ImGui.Button("Apply prototype"))
                Execute(original, value);
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Remove prototype"))
                Execute(original, null);
            ImGui.PopID();
        }
        ImGui.EndDisabled();

        void Add(TerrainFoliageKind kind)
        {
            TerrainFoliagePrototype prototype = new(Guid.NewGuid(), kind);
            Execute(null, prototype);
            TerrainSculptTool.FoliagePrototype = prototype.Id;
        }

        void Execute(TerrainFoliagePrototype? before, TerrainFoliagePrototype? after) =>
            InspectorEditing.TryMaterialAction(context, () => context.Document.Execute(new FoliagePrototypeCommand(terrain, data,
                context.Materials.ResolvePath(terrain.HeightDataAsset), before, after), false));

        AssetReference Asset(string label, AssetReference reference, AssetKind kind)
        {
            InspectorEditing.PrepareField(label);
            AssetDragPayload? dropped = AssetDropField.Draw(label, FoliageAssetName(context, reference), kind);
            return dropped is { } asset ? context.Materials.GetReference(asset.RelativePath) : reference;
        }
    }

    private static float Float(string label, float value, float min, float max, float speed = 0.01f)
    {
        InspectorEditing.PrepareField(label);
        ImGui.PushID(label);
        float previous = value;
        ImGui.DragFloat("##value", ref value, speed, min, max);
        ImGui.PopID();
        return float.IsFinite(value) ? Math.Clamp(value, min, max) : previous;
    }

    private static string FoliageAssetName(EditorContext context, AssetReference reference)
    {
        if (reference.IsEmpty)
            return string.Empty;
        try { return Path.GetFileName(context.Materials.ResolvePath(reference)); }
        catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException) { return reference.Key; }
    }

    private sealed class FoliagePrototypeCommand(Terrain terrain, TerrainData data, string path,
        TerrainFoliagePrototype? before, TerrainFoliagePrototype? after) : IEditorCommand
    {
        private readonly Guid _id = (before ?? after)!.Id;
        private readonly Dictionary<(int X, int Z), byte[]>? _density = before is { } removed && after is null
            ? data.GetFoliageBlocks(removed.Id).ToDictionary(key => key, key => data.GetFoliageDensityBlock(removed.Id, key.X, key.Z)) : null;

        public string Name => "Edit terrain foliage prototype";
        public void Execute() => Apply(after, before);
        public void Undo() => Apply(before, after);

        private void Apply(TerrainFoliagePrototype? value, TerrainFoliagePrototype? rollback)
        {
            terrain.Data = data;
            Set(value);
            try { data.SaveFile(path); }
            catch
            {
                Set(rollback);
                throw;
            }
        }

        private void Set(TerrainFoliagePrototype? value)
        {
            if (value is null)
                data.RemoveFoliagePrototype(_id);
            else
            {
                data.SetFoliagePrototype(value);
                if (_density is not null)
                    foreach (var ((x, z), density) in _density)
                        data.SetFoliageDensityBlock(_id, x, z, density);
            }
        }
    }
}
