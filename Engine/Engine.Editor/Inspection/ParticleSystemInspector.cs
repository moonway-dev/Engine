using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using Engine.Rendering;
using Engine.Scene;
using ImGuiNET;
using MathVector2 = Engine.Mathematics.Vector2;
using MathVector3 = Engine.Mathematics.Vector3;
using MathVector4 = Engine.Mathematics.Vector4;
using MathColor = Engine.Mathematics.Color;
using MathJsonConverterFactory = Engine.Mathematics.MathJsonConverterFactory;

namespace Engine.Editor.Inspection;

internal static class ParticleSystemInspector
{
    private static bool _registered;

    private static readonly JsonSerializerOptions CloneOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { MathJsonConverterFactory.Instance, new JsonStringEnumConverter() },
    };

    public static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        ComponentInspectorHooks.Register<ParticleSystem>(Draw);
    }

    private static bool Draw(EditorContext context, ParticleSystem system)
    {
        ImGui.PushID(system.Id.ToString("N"));
        DrawHeader(system);
        Module(context, system, "Main", system.Main, static s => s.Main, static (s, value) => s.Main = value, true);
        Module(context, system, "Emission", system.Emission, static s => s.Emission, static (s, value) => s.Emission = value);
        Module(context, system, "Shape", system.Shape, static s => s.Shape, static (s, value) => s.Shape = value);
        Module(context, system, "Renderer", system.Renderer, static s => s.Renderer, static (s, value) => s.Renderer = value);
        Module(context, system, "Velocity over Lifetime", system.VelocityOverLifetime, static s => s.VelocityOverLifetime, static (s, value) => s.VelocityOverLifetime = value);
        Module(context, system, "Limit Velocity over Lifetime", system.LimitVelocityOverLifetime, static s => s.LimitVelocityOverLifetime, static (s, value) => s.LimitVelocityOverLifetime = value);
        Module(context, system, "Inherit Velocity", system.InheritVelocity, static s => s.InheritVelocity, static (s, value) => s.InheritVelocity = value);
        Module(context, system, "Lifetime by Emitter Speed", system.LifetimeByEmitterSpeed, static s => s.LifetimeByEmitterSpeed, static (s, value) => s.LifetimeByEmitterSpeed = value);
        Module(context, system, "Force over Lifetime", system.ForceOverLifetime, static s => s.ForceOverLifetime, static (s, value) => s.ForceOverLifetime = value);
        Module(context, system, "Color over Lifetime", system.ColorOverLifetime, static s => s.ColorOverLifetime, static (s, value) => s.ColorOverLifetime = value);
        Module(context, system, "Color by Speed", system.ColorBySpeed, static s => s.ColorBySpeed, static (s, value) => s.ColorBySpeed = value);
        Module(context, system, "Size over Lifetime", system.SizeOverLifetime, static s => s.SizeOverLifetime, static (s, value) => s.SizeOverLifetime = value);
        Module(context, system, "Size by Speed", system.SizeBySpeed, static s => s.SizeBySpeed, static (s, value) => s.SizeBySpeed = value);
        Module(context, system, "Rotation over Lifetime", system.RotationOverLifetime, static s => s.RotationOverLifetime, static (s, value) => s.RotationOverLifetime = value);
        Module(context, system, "Rotation by Speed", system.RotationBySpeed, static s => s.RotationBySpeed, static (s, value) => s.RotationBySpeed = value);
        Module(context, system, "Noise", system.Noise, static s => s.Noise, static (s, value) => s.Noise = value);
        Module(context, system, "External Forces", system.ExternalForces, static s => s.ExternalForces, static (s, value) => s.ExternalForces = value);
        Module(context, system, "Collision", system.Collision, static s => s.Collision, static (s, value) => s.Collision = value);
        Module(context, system, "Triggers", system.Triggers, static s => s.Triggers, static (s, value) => s.Triggers = value);
        Module(context, system, "Sub Emitters", system.SubEmitters, static s => s.SubEmitters, static (s, value) => s.SubEmitters = value);
        Module(context, system, "Texture Sheet Animation", system.TextureSheetAnimation, static s => s.TextureSheetAnimation, static (s, value) => s.TextureSheetAnimation = value);
        Module(context, system, "Trails", system.Trails, static s => s.Trails, static (s, value) => s.Trails = value);
        Module(context, system, "Lights", system.Lights, static s => s.Lights, static (s, value) => s.Lights = value);
        ImGui.PopID();
        return true;
    }

    private static void DrawHeader(ParticleSystem system)
    {
        if (ImGui.SmallButton("Play"))
            system.Play();
        ImGui.SameLine();
        if (ImGui.SmallButton("Pause"))
            system.Pause();
        ImGui.SameLine();
        if (ImGui.SmallButton("Stop"))
            system.Stop();
        ImGui.SameLine();
        if (ImGui.SmallButton("Emit 10"))
            system.Emit(10);
        ImGui.SameLine();
        ImGui.TextDisabled($"{system.ParticleCount} / {system.Main.MaxParticles}");
    }

    private static void Module<T>(EditorContext context, ParticleSystem system, string title, T module, Func<ParticleSystem, T> read, Action<ParticleSystem, T> write, bool open = false)
        where T : class
    {
        ImGuiTreeNodeFlags flags = open ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
        if (!ImGui.CollapsingHeader(title, flags))
            return;
        ImGui.Indent(8f);
        ImGui.PushID(title);
        Type type = module.GetType();
        PropertyInfo? enabledProperty = type.GetProperty(nameof(ParticleEmissionModule.Enabled));
        bool changed = false;
        T clone = Clone(module);
        if (enabledProperty is not null && enabledProperty.PropertyType == typeof(bool))
        {
            bool enabled = (bool)enabledProperty.GetValue(clone)!;
            if (ImGui.Checkbox("Enabled", ref enabled))
            {
                enabledProperty.SetValue(clone, enabled);
                changed = true;
            }
        }
        if (DrawRecord(context, clone, type))
            changed = true;
        ImGui.PopID();
        ImGui.Unindent(8f);
        if (!changed)
            return;
        InspectorEditing.SetComponentProperty(
            context,
            system.Id,
            $"Particle {title}",
            current => read((ParticleSystem)current),
            (current, value) => write((ParticleSystem)current, value),
            clone,
            true);
    }

    private static bool DrawRecord(EditorContext context, object target, Type type)
    {
        bool changed = false;
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(candidate => candidate.MetadataToken))
        {
            if (property.Name == "Enabled"
                || !property.CanRead
                || !property.CanWrite
                || property.GetIndexParameters().Length > 0)
                continue;
            object? value = property.GetValue(target);
            if (DrawField(context, property, ref value))
            {
                property.SetValue(target, value);
                changed = true;
            }
        }
        return changed;
    }

    private static bool DrawField(EditorContext context, PropertyInfo property, ref object? value)
    {
        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        string label = Humanize(property.Name);
        InspectorRangeAttribute? range = property.GetCustomAttribute<InspectorRangeAttribute>();
        if (type == typeof(bool))
        {
            bool current = (bool)value!;
            InspectorEditing.PrepareField(label);
            bool changed = ImGui.Checkbox($"##{property.Name}", ref current);
            if (changed)
                value = current;
            return changed;
        }
        if (type == typeof(int))
        {
            int current = (int)value!;
            InspectorEditing.PrepareField(label);
            bool changed = range is { } intRange
                ? ImGui.SliderInt($"##{property.Name}", ref current, (int)intRange.Min, (int)intRange.Max)
                : ImGui.DragInt($"##{property.Name}", ref current, 0.2f);
            if (changed)
                value = current;
            return changed;
        }
        if (type == typeof(float) || type == typeof(double))
        {
            float current = Convert.ToSingle(value);
            InspectorEditing.PrepareField(label);
            bool changed = range is { } floatRange
                ? ImGui.SliderFloat($"##{property.Name}", ref current, floatRange.Min, floatRange.Max)
                : ImGui.DragFloat($"##{property.Name}", ref current, 0.01f, float.MinValue, float.MaxValue, "%.4g");
            if (changed)
                value = type == typeof(double) ? (double)current : current;
            return changed;
        }
        if (type.IsEnum)
        {
            InspectorEditing.PrepareField(label);
            string[] names = Enum.GetNames(type);
            int index = Math.Max(Array.IndexOf(names, Enum.GetName(type, value!) ?? string.Empty), 0);
            bool changed = ImGui.Combo($"##{property.Name}", ref index, names, names.Length);
            if (changed)
                value = Enum.Parse(type, names[index]);
            return changed;
        }
        if (type == typeof(MathVector2))
        {
            MathVector2 current = (MathVector2)value!;
            Vector2 numerics = new(current.X, current.Y);
            InspectorEditing.PrepareField(label);
            bool changed = ImGui.DragFloat2($"##{property.Name}", ref numerics, 0.01f);
            if (changed)
                value = new MathVector2(numerics.X, numerics.Y);
            InspectorEditing.EndMergeAfterEdit(context);
            return changed;
        }
        if (type == typeof(MathVector3))
        {
            MathVector3 current = (MathVector3)value!;
            Vector3 numerics = new(current.X, current.Y, current.Z);
            InspectorEditing.PrepareField(label);
            bool changed = property.GetCustomAttribute<InspectorColorAttribute>() is not null
                ? ImGui.ColorEdit3($"##{property.Name}", ref numerics)
                : ImGui.DragFloat3($"##{property.Name}", ref numerics, 0.01f);
            if (changed)
                value = new MathVector3(numerics.X, numerics.Y, numerics.Z);
            InspectorEditing.EndMergeAfterEdit(context);
            return changed;
        }
        if (type == typeof(MathVector4))
        {
            MathVector4 current = (MathVector4)value!;
            Vector4 numerics = new(current.X, current.Y, current.Z, current.W);
            InspectorEditing.PrepareField(label);
            bool changed = ImGui.DragFloat4($"##{property.Name}", ref numerics, 0.01f);
            if (changed)
                value = new MathVector4(numerics.X, numerics.Y, numerics.Z, numerics.W);
            InspectorEditing.EndMergeAfterEdit(context);
            return changed;
        }
        if (type == typeof(MathColor))
        {
            MathColor current = (MathColor)value!;
            Vector4 numerics = ParticleWidgets.ToVector4(current);
            InspectorEditing.PrepareField(label);
            bool changed = ImGui.ColorEdit4($"##{property.Name}", ref numerics, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf);
            if (changed)
                value = ParticleWidgets.FromVector4(numerics);
            return changed;
        }
        if (type == typeof(ParticleCurve))
        {
            InspectorEditing.PrepareField(label);
            bool changed = ParticleWidgets.Curve(context, property.Name, (ParticleCurve)value!, out ParticleCurve curve);
            if (changed)
                value = curve;
            return changed;
        }
        if (type == typeof(ParticleGradient))
        {
            InspectorEditing.PrepareField(label);
            bool changed = ParticleWidgets.Gradient(context, property.Name, (ParticleGradient)value!, out ParticleGradient gradient);
            if (changed)
                value = gradient;
            return changed;
        }
        if (type == typeof(AssetReference))
        {
            AssetReference current = (AssetReference)value!;
            InspectorEditing.PrepareField(label);
            string display = current.IsEmpty ? string.Empty : Path.GetFileNameWithoutExtension(current.Key);
            AssetDragPayload? dropped = AssetDropField.Draw(property.Name, display, InferKind(property.Name));
            bool changed = false;
            if (dropped is { } payload)
            {
                value = new AssetReference(payload.RelativePath);
                changed = true;
            }
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && !current.IsEmpty)
            {
                value = default(AssetReference);
                changed = true;
            }
            return changed;
        }
        if (type == typeof(EntityReference))
        {
            EntityReference current = (EntityReference)value!;
            InspectorEditing.PrepareField(label);
            GameObject? target = current.IsEmpty ? null : context.Document.Scene.FindById(current.Id);
            EditorTheme.PushFieldButton();
            bool pressed = ImGui.Button(target is null ? $"None##{property.Name}" : $"{target.Name}##{property.Name}", new Vector2(-1f, 0f));
            ImGui.PopStyleColor(3);
            bool changed = false;
            if (pressed && target is not null)
                context.Document.Select(target);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && !current.IsEmpty)
            {
                value = EntityReference.Empty;
                changed = true;
            }
            if (ImGui.BeginDragDropTarget())
            {
                Guid? dropped = ImGuiDragPayloads.AcceptGameObject();
                if (dropped is Guid droppedId)
                {
                    value = new EntityReference(droppedId);
                    changed = true;
                }
                ImGui.EndDragDropTarget();
            }
            return changed;
        }
        if (type == typeof(ComponentReference))
        {
            ComponentReference current = (ComponentReference)value!;
            InspectorEditing.PrepareField(label);
            Component? component = current.IsEmpty ? null : context.Document.Scene.FindComponentById(current.Id);
            EditorTheme.PushFieldButton();
            bool pressed = ImGui.Button(component is null ? $"None##{property.Name}" : $"{component.ComponentTypeName}##{property.Name}", new Vector2(-1f, 0f));
            ImGui.PopStyleColor(3);
            bool changed = false;
            if (pressed && component is not null)
                context.Document.Select(component.Owner);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && !current.IsEmpty)
            {
                value = ComponentReference.Empty;
                changed = true;
            }
            if (ImGui.BeginDragDropTarget())
            {
                Guid? dropped = ImGuiDragPayloads.AcceptGameObject();
                if (dropped is Guid droppedId && context.Document.Scene.FindById(droppedId) is { } droppedObject)
                {
                    Component? selected = droppedObject.GetComponent<ParticleSystem>() ?? droppedObject.Components.FirstOrDefault();
                    if (selected is not null)
                        value = new ComponentReference(selected.Id);
                    changed = selected is not null;
                }
                ImGui.EndDragDropTarget();
            }
            return changed;
        }
        if (type == typeof(string))
        {
            string current = (string?)value ?? string.Empty;
            InspectorEditing.PrepareField(label);
            bool changed = ImGui.InputText($"##{property.Name}", ref current, 512);
            if (changed)
                value = current;
            return changed;
        }
        if (value is IList list && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            Type elementType = type.GetGenericArguments()[0];
            bool changed = false;
            ImGui.SeparatorText(label);
            for (int index = 0; index < list.Count; index++)
            {
                ImGui.PushID(index);
                object element = list[index]!;
                if (ImGui.TreeNode($"{Humanize(elementType.Name)} {index}"))
                {
                    object clone = CloneObject(element, elementType);
                    if (DrawRecord(context, clone, elementType))
                    {
                        list[index] = clone;
                        changed = true;
                    }
                    ImGui.TreePop();
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                {
                    list.RemoveAt(index);
                    changed = true;
                    ImGui.PopID();
                    index--;
                    continue;
                }
                ImGui.PopID();
            }
            if (ImGui.SmallButton($"+ Add {Humanize(elementType.Name)}"))
            {
                list.Add(Activator.CreateInstance(elementType)!);
                changed = true;
            }
            return changed;
        }
        if (value is not null && type.IsClass && type != typeof(string))
        {
            object clone = CloneObject(value, type);
            bool open = ImGui.TreeNode($"{label}##{property.Name}");
            bool changed = false;
            if (open)
            {
                changed = DrawRecord(context, clone, type);
                ImGui.TreePop();
            }
            if (changed)
                value = clone;
            return changed;
        }
        return false;
    }

    private static AssetKind InferKind(string propertyName)
    {
        if (propertyName.Contains("Material", StringComparison.OrdinalIgnoreCase))
            return AssetKind.Material;
        if (propertyName.Contains("Texture", StringComparison.OrdinalIgnoreCase)
            || propertyName.Contains("Trail", StringComparison.OrdinalIgnoreCase))
            return AssetKind.Texture;
        if (propertyName.Contains("Mesh", StringComparison.OrdinalIgnoreCase))
            return AssetKind.Mesh;
        return AssetKind.Unknown;
    }

    private static T Clone<T>(T value) where T : class => (T)CloneObject(value, typeof(T));

    private static object CloneObject(object value, Type type)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(value, type, CloneOptions);
        return JsonSerializer.Deserialize(json, type, CloneOptions)!;
    }

    private static string Humanize(string name)
    {
        System.Text.StringBuilder builder = new(name.Length + 4);
        for (int index = 0; index < name.Length; index++)
        {
            char current = name[index];
            if (index > 0
                && char.IsUpper(current)
                && (!char.IsUpper(name[index - 1]) || (index + 1 < name.Length && char.IsLower(name[index + 1]))))
                builder.Append(' ');
            builder.Append(current);
        }
        return builder.ToString();
    }
}