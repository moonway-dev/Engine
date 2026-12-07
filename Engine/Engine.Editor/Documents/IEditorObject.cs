using Engine.Editor.Commands;
using ImGuiNET;

namespace Engine.Editor.Documents;

public interface IEditorObject
{
    string Title { get; }
    CommandHistory History { get; }
    bool AllowsSceneEditing => false;
    void Save();

    void DrawInspector(EditorContext context)
    {
        ImGui.TextUnformatted(Title);
        ImGui.BeginDisabled(History.IsAtSavePoint);
        bool save = ImGui.Button("Save");
        ImGui.EndDisabled();
        if (save)
            Save();
    }
}
