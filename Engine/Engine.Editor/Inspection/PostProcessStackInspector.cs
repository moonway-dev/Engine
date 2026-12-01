using System.Numerics;
using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using Engine.Rendering;
using Engine.Scene;
using ImGuiNET;

namespace Engine.Editor.Inspection;

internal static class PostProcessStackInspector
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        ComponentInspectorHooks.Register<PostProcessStack>(Draw);
    }

    private static bool Draw(EditorContext context, PostProcessStack stack)
    {
        ImGui.PushID(stack.Id.ToString("N"));
        List<PostProcessStep> steps = stack.Steps;
        int removeIndex = -1;
        int moveFrom = -1;
        int moveTo = -1;
        for (int index = 0; index < steps.Count; index++)
        {
            ImGui.PushID(index);
            DrawStep(context, stack, steps, index, out bool remove, out int direction);
            ImGui.PopID();
            if (remove)
                removeIndex = index;
            else if (direction != 0)
            {
                moveFrom = index;
                moveTo = Math.Clamp(index + direction, 0, steps.Count - 1);
            }
        }

        if (moveFrom >= 0 && moveFrom != moveTo)
            SetSteps(context, stack, Reordered(steps, moveFrom, moveTo));
        else if (removeIndex >= 0)
            SetSteps(context, stack, Without(steps, removeIndex));

        if (ImGui.SmallButton("Add Effect"))
            SetSteps(context, stack, Appended(steps));

        if (steps.Count == 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.MutedText);
            ImGui.TextWrapped("Add an effect: each entry points at a .slang shader that declares //#param lines.");
            ImGui.PopStyleColor();
        }
        ImGui.PopID();
        return true;
    }

    private static void DrawStep(EditorContext context, PostProcessStack stack, List<PostProcessStep> steps, int index, out bool remove, out int direction)
    {
        PostProcessStep step = steps[index];
        remove = false;
        direction = 0;
        string title = string.IsNullOrWhiteSpace(step.Shader)
            ? $"Effect {index + 1}"
            : Path.GetFileNameWithoutExtension(step.Shader);
        if (!step.Enabled)
            title += " (disabled)";
        bool open = ImGui.CollapsingHeader($"{title}##step");
        if (open)
            DrawBody(context, stack, steps, index, step, ref remove, ref direction);
    }

    private static void DrawBody(EditorContext context, PostProcessStack stack, List<PostProcessStep> steps, int index, PostProcessStep step, ref bool remove, ref int direction)
    {
        bool enabled = step.Enabled;
        if (ImGui.Checkbox("Enabled##step", ref enabled) && enabled != step.Enabled)
            SetStep(context, stack, steps, index, step.Clone(), clone => clone.Enabled = enabled);

        ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.MutedText);
        ImGui.TextUnformatted("Shader");
        ImGui.PopStyleColor();
        string display = step.Shader ?? string.Empty;
        AssetDragPayload? dropped = AssetDropField.Draw($"stepShader{index}", display, AssetKind.Shader);
        if (dropped is { } payload)
            SetStep(context, stack, steps, index, step, clone => clone.Shader = payload.RelativePath);

        InspectorEditing.PrepareField("Stage");
        string stageLabel = step.Stage == PostProcessStage.AfterUI ? "After UI" : "After Post Process";
        if (ImGui.BeginCombo("##stage", stageLabel))
        {
            if (ImGui.Selectable("After Post Process", step.Stage == PostProcessStage.AfterPostProcess)
                && step.Stage != PostProcessStage.AfterPostProcess)
                SetStep(context, stack, steps, index, step, clone => clone.Stage = PostProcessStage.AfterPostProcess);
            if (ImGui.Selectable("After UI", step.Stage == PostProcessStage.AfterUI)
                && step.Stage != PostProcessStage.AfterUI)
                SetStep(context, stack, steps, index, step, clone => clone.Stage = PostProcessStage.AfterUI);
            ImGui.EndCombo();
        }

        InspectorEditing.PrepareField("Order");
        int order = step.Order;
        if (ImGui.DragInt("##order", ref order, 0.2f, 0, 1000))
            SetStep(context, stack, steps, index, step, clone => clone.Order = Math.Clamp(order, 0, 1000));
        InspectorEditing.EndMergeAfterEdit(context);

        if (ImGui.SmallButton("Up") && index > 0)
            direction = -1;
        ImGui.SameLine();
        if (ImGui.SmallButton("Down") && index < steps.Count - 1)
            direction = 1;
        ImGui.SameLine();
        if (ImGui.SmallButton("Remove"))
            remove = true;

        ImGui.Separator();
        DrawParameters(context, stack, steps, index, step);
    }

    private static void DrawParameters(EditorContext context, PostProcessStack stack, List<PostProcessStep> steps, int index, PostProcessStep step)
    {
        string? resolved = PostProcessStack.ResolveShaderPath(context.AssetsRoot, step.Shader);
        if (resolved is null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.MutedText);
            ImGui.TextWrapped(string.IsNullOrWhiteSpace(step.Shader)
                ? "Drop a .slang asset with a //#param header."
                : $"Shader '{step.Shader}' was not found.");
            ImGui.PopStyleColor();
            return;
        }
        PostProcessShaderInfo info = PostProcessShaderInfo.Load(resolved);
        foreach (string error in info.Errors)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.95f, 0.45f, 0.4f, 1f));
            ImGui.TextWrapped(error);
            ImGui.PopStyleColor();
        }
        if (!info.HasHeader)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.MutedText);
            ImGui.TextWrapped("No parameters: add //#param lines to the shader header.");
            ImGui.PopStyleColor();
            return;
        }
        foreach (PostProcessParameter parameter in info.Parameters)
            DrawParameter(context, stack, steps, index, step, parameter);
    }

    private static void DrawParameter(EditorContext context, PostProcessStack stack, List<PostProcessStep> steps, int index, PostProcessStep step, PostProcessParameter parameter)
    {
        float[] current = step.Values.Get(parameter.Name, parameter.DefaultValue);
        float[] edited = (float[])current.Clone();
        InspectorEditing.PrepareField(parameter.Name);
        string id = $"##param_{parameter.Name}";
        bool changed;
        switch (parameter.Type)
        {
            case PostProcessParameterType.Color:
            {
                Vector4 color = new(edited[0], edited[1], edited[2], edited[3]);
                changed = ImGui.ColorEdit4(id, ref color);
                if (changed)
                {
                    edited[0] = color.X;
                    edited[1] = color.Y;
                    edited[2] = color.Z;
                    edited[3] = color.W;
                }
                break;
            }
            case PostProcessParameterType.Float2:
            {
                Vector2 value = new(edited[0], edited[1]);
                changed = parameter.HasRange
                    ? ImGui.SliderFloat2(id, ref value, parameter.Min, parameter.Max)
                    : ImGui.DragFloat2(id, ref value, 0.01f);
                edited[0] = value.X;
                edited[1] = value.Y;
                break;
            }
            case PostProcessParameterType.Float3:
            {
                Vector3 value = new(edited[0], edited[1], edited[2]);
                changed = parameter.HasRange
                    ? ImGui.SliderFloat3(id, ref value, parameter.Min, parameter.Max)
                    : ImGui.DragFloat3(id, ref value, 0.01f);
                edited[0] = value.X;
                edited[1] = value.Y;
                edited[2] = value.Z;
                break;
            }
            case PostProcessParameterType.Float4:
            {
                Vector4 value = new(edited[0], edited[1], edited[2], edited[3]);
                changed = parameter.HasRange
                    ? ImGui.SliderFloat4(id, ref value, parameter.Min, parameter.Max)
                    : ImGui.DragFloat4(id, ref value, 0.01f);
                edited[0] = value.X;
                edited[1] = value.Y;
                edited[2] = value.Z;
                edited[3] = value.W;
                break;
            }
            case PostProcessParameterType.Int:
            {
                int value = (int)MathF.Round(edited[0]);
                changed = parameter.HasRange
                    ? ImGui.SliderInt(id, ref value, (int)parameter.Min, (int)parameter.Max)
                    : ImGui.DragInt(id, ref value, 0.2f);
                edited[0] = value;
                break;
            }
            case PostProcessParameterType.Bool:
            {
                bool value = edited[0] >= 0.5f;
                changed = ImGui.Checkbox(id, ref value);
                edited[0] = value ? 1f : 0f;
                break;
            }
            default:
            {
                float value = edited[0];
                changed = parameter.HasRange
                    ? ImGui.SliderFloat(id, ref value, parameter.Min, parameter.Max)
                    : ImGui.DragFloat(id, ref value, 0.01f);
                edited[0] = value;
                break;
            }
        }
        if (parameter.Tooltip is { Length: > 0 } tooltip && ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
        if (changed && !current.AsSpan().SequenceEqual(edited))
            SetStep(context, stack, steps, index, step, clone => clone.Values.Set(parameter.Name, edited));
        InspectorEditing.EndMergeAfterEdit(context);
    }

    private static void SetStep(EditorContext context, PostProcessStack stack, List<PostProcessStep> steps, int index, PostProcessStep step, Action<PostProcessStep> mutate)
    {
        PostProcessStep clone = step.Clone();
        mutate(clone);
        List<PostProcessStep> updated = [.. steps];
        updated[index] = clone;
        SetSteps(context, stack, updated);
    }

    private static void SetSteps(EditorContext context, PostProcessStack stack, List<PostProcessStep> updated) =>
        InspectorEditing.SetComponentProperty<List<PostProcessStep>>(
            context,
            stack.Id,
            "Steps",
            component => ((PostProcessStack)component).Steps,
            (component, next) => ((PostProcessStack)component).Steps = next,
            updated);

    private static List<PostProcessStep> Appended(List<PostProcessStep> steps)
    {
        List<PostProcessStep> updated = [.. steps.Select(step => step.Clone())];
        updated.Add(new PostProcessStep { Order = steps.Count });
        return updated;
    }

    private static List<PostProcessStep> Without(List<PostProcessStep> steps, int index)
    {
        List<PostProcessStep> updated = [.. steps.Select(step => step.Clone())];
        updated.RemoveAt(index);
        return updated;
    }

    private static List<PostProcessStep> Reordered(List<PostProcessStep> steps, int from, int to)
    {
        List<PostProcessStep> updated = [.. steps.Select(step => step.Clone())];
        PostProcessStep moved = updated[from];
        updated.RemoveAt(from);
        updated.Insert(to, moved);
        return updated;
    }
}
