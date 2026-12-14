using System.Numerics;
using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using ImGuiNET;
using ImVector3 = System.Numerics.Vector3;
using ImVector4 = System.Numerics.Vector4;

namespace Engine.Editor.Inspection;

internal static class DecalInspector
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        ComponentInspectorHooks.Register<Decal>(Draw);
    }

    private static bool Draw(EditorContext context, Decal decal)
    {
        ImGui.PushID(decal.Id.ToString("N"));

        InspectorEditing.PrepareField("Material");
        AssetDragPayload? dropped = AssetDropField.Draw("material", decal.MaterialAsset.IsEmpty ? string.Empty : decal.MaterialAsset.Key, AssetKind.Material);
        if (dropped is { } payload)
            SetProperty(context, decal, nameof(Decal.MaterialAsset), component => ((Decal)component).MaterialAsset,
                (component, value) => ((Decal)component).MaterialAsset = value, new AssetReference(payload.RelativePath));

        Color color = decal.Color;
        ImVector4 rgba = new(color.R, color.G, color.B, color.A);
        InspectorEditing.PrepareField("Color");
        if (ImGui.ColorEdit4("##color", ref rgba, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
            SetProperty(context, decal, nameof(Decal.Color), component => ((Decal)component).Color,
                (component, value) => ((Decal)component).Color = value, new Color(rgba.X, rgba.Y, rgba.Z, rgba.W));

        ImVector3 size = new(decal.Size.X, decal.Size.Y, decal.Size.Z);
        InspectorEditing.PrepareField("Size");
        if (ImGui.DragFloat3("##size", ref size, 0.01f, 0.01f, 1000f))
            SetProperty(context, decal, nameof(Decal.Size), component => ((Decal)component).Size,
                (component, value) => ((Decal)component).Size = value, new Engine.Mathematics.Vector3(size.X, size.Y, size.Z));

        float opacity = decal.Opacity;
        InspectorEditing.PrepareField("Opacity");
        if (ImGui.SliderFloat("##opacity", ref opacity, 0f, 1f))
            SetProperty(context, decal, nameof(Decal.Opacity), component => ((Decal)component).Opacity,
                (component, value) => ((Decal)component).Opacity = value, opacity);

        float angleFade = decal.AngleFade;
        InspectorEditing.PrepareField("Angle Fade");
        if (ImGui.SliderFloat("##angleFade", ref angleFade, 0f, 180f, "%.0f°"))
            SetProperty(context, decal, nameof(Decal.AngleFade), component => ((Decal)component).AngleFade,
                (component, value) => ((Decal)component).AngleFade = value, angleFade);

        InspectorEditing.EndMergeAfterEdit(context);
        ImGui.PopID();
        return true;
    }

    private static void SetProperty<T>(EditorContext context, Decal decal, string property, Func<Component, T> read, Action<Component, T> write, T value) =>
        InspectorEditing.SetComponentProperty(context, decal.Id, property, read, write, value);
}
