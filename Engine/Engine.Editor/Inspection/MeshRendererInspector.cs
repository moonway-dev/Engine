using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using Engine.Rendering;
using Engine.Scene;
using ImGuiNET;

namespace Engine.Editor.Inspection;

internal static class MeshRendererInspector
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        ComponentInspectorHooks.Register<MeshRenderer>(Draw);
    }

    private static bool Draw(EditorContext context, MeshRenderer renderer)
    {
        if (renderer.Parts.Count == 0)
            return false;

        ImGui.PushID(renderer.Id.ToString("N"));
        DrawHeader(context, renderer);
        ImGui.Separator();
        for (int index = 0; index < renderer.Parts.Count; index++)
        {
            ImGui.PushID(index);
            DrawPart(context, renderer, index);
            ImGui.PopID();
        }
        ImGui.PopID();
        return true;
    }

    private static void DrawHeader(EditorContext context, MeshRenderer renderer)
    {
        InspectorEditing.PrepareField("Model");
        ImGui.TextUnformatted(renderer.ResourceKey);
        AssetDragPayload? dropped = AssetDropField.Draw($"meshResource{renderer.Id:N}", string.Empty, AssetKind.Mesh);
        if (dropped is { } payload)
        {
            SetProperty(context, renderer, nameof(MeshRenderer.ResourceKey), component => ((MeshRenderer)component).ResourceKey,
                (component, value) => ((MeshRenderer)component).ResourceKey = value, payload.RelativePath);
        }

        InspectorEditing.PrepareField("Mode");
        MeshRenderingMode mode = renderer.RenderingMode;
        if (ImGui.BeginCombo("##mode", mode.ToString()))
        {
            foreach (MeshRenderingMode value in Enum.GetValues<MeshRenderingMode>())
            {
                if (ImGui.Selectable(value.ToString(), value == mode) && value != mode)
                {
                    SetProperty(context, renderer, nameof(MeshRenderer.RenderingMode), component => ((MeshRenderer)component).RenderingMode,
                        (component, next) => ((MeshRenderer)component).RenderingMode = next, value);
                }
            }
            ImGui.EndCombo();
        }

        InspectorEditing.PrepareField("LOD");
        MeshLodMode lodMode = renderer.LodMode;
        if (ImGui.BeginCombo("##lod", lodMode.ToString()))
        {
            foreach (MeshLodMode value in Enum.GetValues<MeshLodMode>())
            {
                if (ImGui.Selectable(value.ToString(), value == lodMode) && value != lodMode)
                {
                    SetProperty(context, renderer, nameof(MeshRenderer.LodMode), component => ((MeshRenderer)component).LodMode,
                        (component, next) => ((MeshRenderer)component).LodMode = next, value);
                }
            }
            ImGui.EndCombo();
        }
        if (lodMode == MeshLodMode.Forced)
        {
            InspectorEditing.PrepareField("LOD level");
            int level = renderer.ForcedLodLevel;
            if (ImGui.DragInt("##lodLevel", ref level, 0.2f, 0, 8))
            {
                int clamped = Math.Clamp(level, 0, 8);
                SetProperty(context, renderer, nameof(MeshRenderer.ForcedLodLevel), component => ((MeshRenderer)component).ForcedLodLevel,
                    (component, next) => ((MeshRenderer)component).ForcedLodLevel = next, clamped);
            }
        }
        InspectorEditing.PrepareField("LOD bias");
        float bias = renderer.LodBias;
        if (ImGui.SliderFloat("##lodBias", ref bias, 0.05f, 4f))
        {
            SetProperty(context, renderer, nameof(MeshRenderer.LodBias), component => ((MeshRenderer)component).LodBias,
                (component, next) => ((MeshRenderer)component).LodBias = next, bias);
        }
        InspectorEditing.EndMergeAfterEdit(context);
    }

    private static void DrawPart(EditorContext context, MeshRenderer renderer, int index)
    {
        MeshPart part = renderer.Parts[index];
        string title = part.MaterialAsset.IsEmpty
            ? $"Material {index + 1}"
            : $"{index + 1}. {AssetName(context, part.MaterialAsset)}";
        if (!ImGui.CollapsingHeader(title))
            return;

        AssetDragPayload? material = AssetDropField.Draw(
            $"partMaterial{index}",
            part.MaterialAsset.IsEmpty ? string.Empty : AssetName(context, part.MaterialAsset),
            AssetKind.Material);
        if (material is { } payload)
        {
            SetPart(context, renderer, index, edited => edited.MaterialAsset = new AssetReference(payload.RelativePath));
        }

        if (!part.MaterialAsset.IsEmpty)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Inline"))
                SetPart(context, renderer, index, edited => edited.MaterialAsset = default);
            return;
        }

        MaterialProperties properties = part.Properties;
        System.Numerics.Vector3 albedo = new(properties.AlbedoColor.X, properties.AlbedoColor.Y, properties.AlbedoColor.Z);
        InspectorEditing.PrepareField("Albedo");
        if (ImGui.ColorEdit3("##albedo", ref albedo))
            SetPart(context, renderer, index, edited => edited.Properties = edited.Properties with { AlbedoColor = new Engine.Mathematics.Vector3(albedo.X, albedo.Y, albedo.Z) });

        InspectorEditing.PrepareField("Metallic");
        float metallic = properties.Metallic;
        if (ImGui.SliderFloat("##metallic", ref metallic, 0f, 1f))
            SetPart(context, renderer, index, edited => edited.Properties = edited.Properties with { Metallic = metallic });

        InspectorEditing.PrepareField("Roughness");
        float roughness = properties.Roughness;
        if (ImGui.SliderFloat("##roughness", ref roughness, 0.045f, 1f))
            SetPart(context, renderer, index, edited => edited.Properties = edited.Properties with { Roughness = roughness });

        InspectorEditing.PrepareField("Emission");
        float emission = properties.EmissiveIntensity;
        if (ImGui.DragFloat("##emission", ref emission, 0.01f, 0f, 10f))
            SetPart(context, renderer, index, edited => edited.Properties = edited.Properties with { EmissiveIntensity = emission });

        InspectorEditing.PrepareField("UV scale");
        System.Numerics.Vector2 uvScale = new(properties.UvScale.X, properties.UvScale.Y);
        if (ImGui.DragFloat2("##uvScale", ref uvScale, 0.01f))
            SetPart(context, renderer, index, edited => edited.Properties = edited.Properties with { UvScale = new Engine.Mathematics.Vector2(uvScale.X, uvScale.Y) });

        InspectorEditing.PrepareField("Normal scale");
        float normalScale = properties.NormalScale;
        if (ImGui.DragFloat("##normalScale", ref normalScale, 0.01f, 0f, 4f))
            SetPart(context, renderer, index, edited => edited.Properties = edited.Properties with { NormalScale = normalScale });

        InspectorEditing.PrepareField("AO strength");
        float aoStrength = properties.AoStrength;
        if (ImGui.SliderFloat("##aoStrength", ref aoStrength, 0f, 1f))
            SetPart(context, renderer, index, edited => edited.Properties = edited.Properties with { AoStrength = aoStrength });
        InspectorEditing.EndMergeAfterEdit(context);

        DrawTexture(context, renderer, index, "Albedo", properties.AlbedoTexture, static (value, texture) => value with { AlbedoTexture = texture });
        DrawTexture(context, renderer, index, "Metallic", properties.MetallicTexture, static (value, texture) => value with { MetallicTexture = texture });
        DrawTexture(context, renderer, index, "Roughness", properties.RoughnessTexture, static (value, texture) => value with { RoughnessTexture = texture });
        DrawTexture(context, renderer, index, "Normal", properties.NormalTexture, static (value, texture) => value with { NormalTexture = texture });
        DrawTexture(context, renderer, index, "AO", properties.AmbientOcclusionTexture, static (value, texture) => value with { AmbientOcclusionTexture = texture });
        DrawTexture(context, renderer, index, "Emission", properties.EmissionTexture, static (value, texture) => value with { EmissionTexture = texture });
    }

    private static void DrawTexture(
        EditorContext context,
        MeshRenderer renderer,
        int index,
        string label,
        AssetReference current,
        Func<MaterialProperties, AssetReference, MaterialProperties> mutate)
    {
        AssetDragPayload? dropped = AssetDropField.Draw(
            $"partTexture{index}_{label}",
            current.IsEmpty ? string.Empty : AssetName(context, current),
            AssetKind.Texture);
        if (dropped is not { } payload)
            return;
        AssetReference next = new(payload.RelativePath);
        SetPart(context, renderer, index, edited => edited.Properties = mutate(edited.Properties, next));
    }

    private static string AssetName(EditorContext context, AssetReference reference)
    {
        if (reference.IsEmpty)
            return string.Empty;
        try
        {
            string path = context.ModelAssets is { } assets
                ? assets.ResolvePath(reference)
                : context.Materials.ResolvePath(reference);
            return Path.GetFileNameWithoutExtension(path);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException)
        {
            return reference.Key;
        }
    }

    private static void SetPart(EditorContext context, MeshRenderer renderer, int index, Action<MeshPart> mutate)
    {
        if (index < 0 || index >= renderer.Parts.Count)
            return;
        List<MeshPart> updated = [.. renderer.Parts.Select(part => part.Clone())];
        mutate(updated[index]);
        SetProperty(context, renderer, nameof(MeshRenderer.Parts),
            component => ((MeshRenderer)component).Parts,
            (component, value) => ((MeshRenderer)component).Parts = value,
            updated);
    }

    private static void SetProperty<T>(EditorContext context, MeshRenderer renderer, string property, Func<Component, T> read, Action<Component, T> write, T value) =>
        InspectorEditing.SetComponentProperty(context, renderer.Id, property, read, write, value);
}