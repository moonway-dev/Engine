using Engine.Editor.Models;
using ImGuiNET;
using System.Numerics;

namespace Engine.Editor.DragDrop;

internal static class AssetDropField
{
    public static AssetDragPayload? Draw(string id, string displayName, AssetKind acceptedKind)
    {
        ImGui.PushID(id);
        bool assigned = !string.IsNullOrWhiteSpace(displayName);
        EditorTheme.PushFieldButton();
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        string text = assigned ? displayName : "None";
        if (!assigned)
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.MutedText);
        ImGui.Button(text + "##AssetDropField", new Vector2(-1f, 0f));
        if (!assigned)
            ImGui.PopStyleColor();

        AssetDragPayload? dropped = null;
        if (ImGui.BeginDragDropTarget())
        {
            AssetDragPayload? payload = ImGuiDragPayloads.AcceptAsset();
            if (payload is { } value && (acceptedKind == AssetKind.Unknown || value.Kind == acceptedKind))
                dropped = value;
            ImGui.EndDragDropTarget();
        }
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar();
        ImGui.PopID();
        return dropped;
    }
}
