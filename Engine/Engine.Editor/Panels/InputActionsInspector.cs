using Engine.Editor.Documents;
using Engine.Platform;
using ImGuiNET;

namespace Engine.Editor.Panels;

internal static class InputActionsInspector
{
    private static readonly string[] Controls =
    [
        ..Enum.GetValues<KeyCode>().Where(key => key != KeyCode.Unknown).Distinct().Select(key => key.ToString()),
        ..Enum.GetValues<MouseButton>().Select(button => $"Mouse/{button}"),
        "Mouse/X", "Mouse/Y", "Mouse/ScrollX", "Mouse/ScrollY",
    ];

    public static void Draw(InputActionsDocument document)
    {
        ImGui.TextUnformatted(document.Title);
        if (ImGui.Button("Add Action"))
        {
            string name = "New Action";
            for (int suffix = 2; document.Actions.ContainsKey(name); suffix++)
                name = $"New Action {suffix}";
            document.Edit(actions => actions.Add(name, []));
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(!document.IsDirty);
        if (ImGui.Button("Save"))
            document.Save();
        ImGui.EndDisabled();

        foreach (var (action, bindings) in document.Actions)
        {
            ImGui.PushID(action);
            if (ImGui.CollapsingHeader(action, ImGuiTreeNodeFlags.DefaultOpen))
                DrawAction(document, action, bindings);
            ImGui.PopID();
        }
    }

    private static void DrawAction(InputActionsDocument document, string action, string[] bindings)
    {
        string name = action;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputTextWithHint("##Action", "Action name", ref name, 128, ImGuiInputTextFlags.EnterReturnsTrue))
        {
            name = name.Trim();
            if (name.Length > 0 && !document.Actions.ContainsKey(name))
                document.Edit(actions => { actions.Remove(action); actions.Add(name, bindings); });
            return;
        }
        for (int index = 0; index < bindings.Length; index++)
        {
            ImGui.PushID(index);
            string? control = DrawBinding(bindings[index]);
            ImGui.SameLine();
            bool remove = ImGui.SmallButton("Remove");
            ImGui.PopID();
            if (remove)
            {
                document.Edit(actions => actions[action] = [..bindings.Where((_, slot) => slot != index)]);
                return;
            }
            if (control is not null)
            {
                string[] updated = (string[])bindings.Clone();
                updated[index] = control;
                document.Edit(actions => actions[action] = updated);
                return;
            }
        }
        if (ImGui.SmallButton("Add Binding"))
            document.Edit(actions => actions[action] = [..bindings, "Space"]);
        ImGui.SameLine();
        if (ImGui.SmallButton("Remove Action"))
            document.Edit(actions => actions.Remove(action));
    }

    private static string? DrawBinding(string current)
    {
        ImGui.SetNextItemWidth(-ImGui.CalcTextSize("Remove").X - ImGui.GetStyle().FramePadding.X * 2f - ImGui.GetStyle().ItemSpacing.X);
        if (!ImGui.BeginCombo("##Binding", current))
            return null;
        string? selected = null;
        foreach (string control in Controls)
        {
            if (ImGui.Selectable(control, control == current) && control != current)
                selected = control;
            if (control == current)
                ImGui.SetItemDefaultFocus();
        }
        ImGui.EndCombo();
        return selected;
    }
}
