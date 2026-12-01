using System.Numerics;
using MathColor = Engine.Mathematics.Color;
using MathUtil = Engine.Mathematics.MathUtil;
using Engine.Rendering;
using ImGuiNET;

namespace Engine.Editor.Inspection;

internal static class ParticleWidgets
{
    private const float CurveHeight = 58f;
    private const float GradientHeight = 18f;

    internal static bool Curve(EditorContext context, string id, ParticleCurve source, out ParticleCurve result)
    {
        result = source with { Keys = [.. source.Keys], MaxKeys = [.. source.MaxKeys] };
        bool changed = false;
        bool curvesActive = result.Mode is ParticleCurveMode.Curve or ParticleCurveMode.TwoCurves;

        ImGui.PushID(id);
        float width = MathF.Max(ImGui.GetContentRegionAvail().X * 0.5f, 120f);
        ImGui.SetNextItemWidth(width);
        int mode = (int)result.Mode;
        string[] modes = ["Constant", "Curve", "Two Constants", "Two Curves"];
        if (ImGui.Combo("##curveMode", ref mode, modes, modes.Length))
        {
            result = result with { Mode = (ParticleCurveMode)mode };
            changed = true;
        }
        ImGui.SameLine();
        if (result.Mode is ParticleCurveMode.Curve or ParticleCurveMode.TwoCurves)
        {
            int wrap = (int)result.Wrap;
            string[] wraps = ["Clamp", "Loop", "Ping Pong"];
            ImGui.SetNextItemWidth(90f);
            if (ImGui.Combo("##curveWrap", ref wrap, wraps, wraps.Length))
            {
                result = result with { Wrap = (ParticleCurveWrap)wrap };
                changed = true;
            }
            ImGui.SameLine();
            float count = result.WrapCount;
            ImGui.SetNextItemWidth(70f);
            if (ImGui.DragFloat("##curveCount", ref count, 0.01f, 1f, 32f))
            {
                result = result with { WrapCount = MathF.Max(count, 1f) };
                changed = true;
            }
        }
        else if (result.Mode == ParticleCurveMode.TwoConstants)
        {
            float min = result.Constant;
            float max = result.ConstantMax;
            ImGui.SetNextItemWidth(70f);
            bool minChanged = ImGui.DragFloat("##curveMin", ref min, 0.01f);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(70f);
            bool maxChanged = ImGui.DragFloat("##curveMax", ref max, 0.01f);
            if (minChanged || maxChanged)
            {
                result = result with { Constant = min, ConstantMax = max };
                changed = true;
            }
        }
        else
        {
            float constant = result.Constant;
            ImGui.SetNextItemWidth(90f);
            if (ImGui.DragFloat("##curveConstant", ref constant, 0.01f))
            {
                result = result with { Constant = constant };
                changed = true;
            }
        }

        if (curvesActive)
            changed |= CurveCanvas(context, result, out result);

        ImGui.PopID();
        return changed;
    }

    private static bool CurveCanvas(EditorContext context, ParticleCurve source, out ParticleCurve result)
    {
        result = source;
        bool changed = false;
        bool twoCurves = source.Mode == ParticleCurveMode.TwoCurves;
        float height = CurveHeight;
        Vector2 origin = ImGui.GetCursorScreenPos();
        float width = MathF.Max(ImGui.GetContentRegionAvail().X, 160f);
        ImGui.InvisibleButton("##curveCanvas", new Vector2(width, height));
        Vector2 minimum = ImGui.GetItemRectMin();
        Vector2 maximum = ImGui.GetItemRectMax();
        ImDrawListPtr draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(minimum, maximum, 0xFF1B1E24);
        draw.AddRect(minimum, maximum, 0xFF3A3F4A);

        List<ParticleCurveKey> keys = source.Keys;
        if (keys.Count == 0)
        {
            keys = [new ParticleCurveKey { Time = 0f, Value = 0f }, new ParticleCurveKey { Time = 1f, Value = 1f }];
            result = result with { Keys = keys };
            changed = true;
        }
        float minValue = float.MaxValue;
        float maxValue = float.MinValue;
        foreach (ParticleCurveKey key in keys)
        {
            minValue = MathF.Min(minValue, key.Value);
            maxValue = MathF.Max(maxValue, key.Value);
        }
        if (maxValue - minValue < 1e-4f)
        {
            minValue -= 1f;
            maxValue += 1f;
        }
        float padding = (maxValue - minValue) * 0.12f;
        minValue -= padding;
        maxValue += padding;
        float span = maxValue - minValue;

        Vector2 ToScreen(float time, float value) => new(
            minimum.X + Math.Clamp(time, 0f, 1f) * width,
            maximum.Y - (value - minValue) / span * height);

        int segments = 96;
        Vector2 previousPoint = ToScreen(0f, source.Evaluate(0f, 0f));
        for (int index = 1; index <= segments; index++)
        {
            float time = (float)index / segments;
            Vector2 point = ToScreen(time, source.Evaluate(time, 0f));
            draw.AddLine(previousPoint, point, 0xFF7FB2FF, 1.5f);
            previousPoint = point;
        }
        if (twoCurves)
        {
            previousPoint = ToScreen(0f, source.Evaluate(0f, 1f));
            for (int index = 1; index <= segments; index++)
            {
                float time = (float)index / segments;
                Vector2 point = ToScreen(time, source.Evaluate(time, 1f));
                draw.AddLine(previousPoint, point, 0x667FB2FF, 1f);
                previousPoint = point;
            }
        }

        Vector2 mouse = ImGui.GetIO().MousePos;
        int hoveredKey = -1;
        for (int index = 0; index < keys.Count; index++)
        {
            Vector2 screen = ToScreen(keys[index].Time, keys[index].Value);
            float distance = (screen - mouse).Length();
            if (distance < 7f)
                hoveredKey = index;
            bool selected = _selectedCurveKey == index;
            draw.AddCircleFilled(screen, selected ? 4.5f : 3.5f, selected ? 0xFFFFFFFF : 0xFF9CC4FF);
        }

        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            float time = Math.Clamp((mouse.X - minimum.X) / width, 0f, 1f);
            float value = minValue + (maximum.Y - mouse.Y) / height * span;
            List<ParticleCurveKey> updated = [.. keys, new ParticleCurveKey { Time = time, Value = value }];
            updated.Sort(static (left, right) => left.Time.CompareTo(right.Time));
            result = result with { Keys = updated };
            _selectedCurveKey = updated.FindIndex(key => MathF.Abs(key.Time - time) < 1e-4f && MathF.Abs(key.Value - value) < 1e-4f);
            changed = true;
        }
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && hoveredKey >= 0)
            _selectedCurveKey = hoveredKey;
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && hoveredKey >= 0 && keys.Count > 2)
        {
            List<ParticleCurveKey> updated = [.. keys];
            updated.RemoveAt(hoveredKey);
            result = result with { Keys = updated };
            _selectedCurveKey = Math.Min(_selectedCurveKey, updated.Count - 1);
            changed = true;
        }
        if (ImGui.IsItemActive() && _selectedCurveKey >= 0 && _selectedCurveKey < keys.Count && ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            ParticleCurveKey key = keys[_selectedCurveKey];
            float time = Math.Clamp((mouse.X - minimum.X) / width, 0f, 1f);
            float value = minValue + (maximum.Y - mouse.Y) / height * span;
            if (MathF.Abs(time - key.Time) > 1e-5f || MathF.Abs(value - key.Value) > 1e-5f)
            {
                ParticleCurveKey updated = key with { Time = time, Value = value };
                keys[_selectedCurveKey] = updated;
                keys.Sort(static (left, right) => left.Time.CompareTo(right.Time));
                _selectedCurveKey = keys.FindIndex(candidate => ReferenceEquals(candidate, updated));
                result = result with { Keys = [.. keys] };
                changed = true;
            }
        }
        if (ImGui.IsItemDeactivated())
            context.History.EndMergeGroup();
        return changed;
    }

    private static int _selectedCurveKey = -1;
    private static int _selectedGradientKey = -1;
    private static int _selectedAlphaKey = -1;
    private static bool _editGradientB;

    internal static bool Gradient(EditorContext context, string id, ParticleGradient source, out ParticleGradient result)
    {
        result = source with
        {
            Keys = [.. source.Keys],
            MaxKeys = [.. source.MaxKeys],
            AlphaKeys = [.. source.AlphaKeys],
            MaxAlphaKeys = [.. source.MaxAlphaKeys],
        };
        bool changed = false;
        ImGui.PushID(id);
        float width = MathF.Max(ImGui.GetContentRegionAvail().X * 0.5f, 120f);
        ImGui.SetNextItemWidth(width);
        int mode = (int)result.Mode;
        string[] modes = ["Color", "Gradient", "Two Colors", "Two Gradients", "Random Color"];
        if (ImGui.Combo("##gradientMode", ref mode, modes, modes.Length))
        {
            result = result with { Mode = (ParticleGradientMode)mode };
            changed = true;
        }
        if (result.Mode is ParticleGradientMode.Color or ParticleGradientMode.TwoColors)
        {
            ImGui.SameLine();
            Vector4 color = ToVector4(result.Color);
            ImGui.SetNextItemWidth(110f);
            if (ImGui.ColorEdit4("##gradientColor", ref color, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
            {
                result = result with { Color = FromVector4(color) };
                changed = true;
            }
            if (result.Mode == ParticleGradientMode.TwoColors)
            {
                ImGui.SameLine();
                Vector4 second = ToVector4(result.ColorMax);
                ImGui.SetNextItemWidth(110f);
                if (ImGui.ColorEdit4("##gradientColorMax", ref second, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
                {
                    result = result with { ColorMax = FromVector4(second) };
                    changed = true;
                }
            }
        }
        else if (result.Mode != ParticleGradientMode.RandomColor)
        {
            if (result.Mode == ParticleGradientMode.TwoGradients)
            {
                ImGui.SameLine();
                bool editB = _editGradientB;
                if (ImGui.Checkbox("B##gradientEditB", ref editB))
                    _editGradientB = editB;
            }
            changed |= GradientCanvas(context, ref result);
        }
        ImGui.PopID();
        return changed;
    }

    private static bool GradientCanvas(EditorContext context, ref ParticleGradient gradient)
    {
        bool changed = false;
        List<ParticleGradientKey> colorKeys = _editGradientB ? gradient.MaxKeys : gradient.Keys;
        List<ParticleGradientAlphaKey> alphaKeys = _editGradientB ? gradient.MaxAlphaKeys : gradient.AlphaKeys;
        float width = MathF.Max(ImGui.GetContentRegionAvail().X, 160f);
        Vector2 origin = ImGui.GetCursorScreenPos();
        Vector2 colorMin = origin;
        Vector2 colorMax = origin + new Vector2(width, GradientHeight);
        Vector2 alphaMin = colorMax + new Vector2(0f, 3f);
        Vector2 alphaMax = alphaMin + new Vector2(width, 8f);
        ImGui.Dummy(new Vector2(width, GradientHeight + 14f));
        ImDrawListPtr draw = ImGui.GetWindowDrawList();
        const int bars = 64;
        for (int index = 0; index < bars; index++)
        {
            float t = (index + 0.5f) / bars;
            MathColor color = gradient.Evaluate(t, 0f);
            color.A = 1f;
            Vector2 start = colorMin + new Vector2(width * index / bars, 0f);
            Vector2 end = colorMin + new Vector2(width * (index + 1) / bars, GradientHeight);
            draw.AddRectFilled(start, end, ToColorU32(color));
            float alpha = AlphaAt(alphaKeys, t);
            Vector2 alphaStart = alphaMin + new Vector2(width * index / bars, 0f);
            Vector2 alphaEnd = alphaMin + new Vector2(width * (index + 1) / bars, 8f);
            draw.AddRectFilled(alphaStart, alphaEnd, ToColorU32(new MathColor(1f, 1f, 1f, alpha)));
        }
        MathColor marker = new(0.55f, 0.72f, 1f, 1f);
        Vector2 mouse = ImGui.GetIO().MousePos;
        int hoveredColor = -1;
        int hoveredAlpha = -1;
        for (int index = 0; index < colorKeys.Count; index++)
        {
            Vector2 position = new(colorMin.X + colorKeys[index].Time * width, colorMax.Y);
            draw.AddTriangleFilled(position + new Vector2(-4f, 0f), position + new Vector2(4f, 0f), position + new Vector2(0f, 5f), 0xFFD6E4FF);
            if ((mouse - position).Length() < 7f)
                hoveredColor = index;
            if (index == _selectedGradientKey)
                draw.AddCircle(position + new Vector2(0f, 5f), 3f, ToColorU32(marker));
        }
        for (int index = 0; index < alphaKeys.Count; index++)
        {
            Vector2 position = new(alphaMin.X + alphaKeys[index].Time * width, alphaMax.Y);
            draw.AddRectFilled(position + new Vector2(-2f, 0f), position + new Vector2(2f, 4f), 0xFFD6E4FF);
            if ((mouse - position).Length() < 6f)
                hoveredAlpha = index;
        }

        bool hoveredColorBar = mouse.X >= colorMin.X && mouse.X <= colorMax.X && mouse.Y >= colorMin.Y && mouse.Y <= colorMax.Y;
        bool hoveredAlphaBar = mouse.X >= alphaMin.X && mouse.X <= alphaMax.X && mouse.Y >= alphaMin.Y - 2f && mouse.Y <= alphaMax.Y + 4f;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (hoveredColor >= 0)
                _selectedGradientKey = hoveredColor;
            else if (hoveredAlpha >= 0)
                _selectedAlphaKey = hoveredAlpha;
            else if (hoveredColorBar)
            {
                float time = Math.Clamp((mouse.X - colorMin.X) / width, 0f, 1f);
                colorKeys.Add(new ParticleGradientKey { Time = time, Color = gradient.Evaluate(time, 0f) });
                colorKeys.Sort(static (left, right) => left.Time.CompareTo(right.Time));
                _selectedGradientKey = colorKeys.FindIndex(key => MathF.Abs(key.Time - time) < 1e-4f);
                changed = true;
            }
            else if (hoveredAlphaBar)
            {
                float time = Math.Clamp((mouse.X - alphaMin.X) / width, 0f, 1f);
                alphaKeys.Add(new ParticleGradientAlphaKey { Time = time, Alpha = AlphaAt(alphaKeys, time) });
                alphaKeys.Sort(static (left, right) => left.Time.CompareTo(right.Time));
                _selectedAlphaKey = alphaKeys.FindIndex(key => MathF.Abs(key.Time - time) < 1e-4f);
                changed = true;
            }
        }
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            if (hoveredColor >= 0 && colorKeys.Count > 2)
            {
                colorKeys.RemoveAt(hoveredColor);
                _selectedGradientKey = Math.Min(_selectedGradientKey, colorKeys.Count - 1);
                changed = true;
            }
            else if (hoveredAlpha >= 0 && alphaKeys.Count > 2)
            {
                alphaKeys.RemoveAt(hoveredAlpha);
                _selectedAlphaKey = Math.Min(_selectedAlphaKey, alphaKeys.Count - 1);
                changed = true;
            }
        }
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            if (hoveredColorBar && _selectedGradientKey >= 0 && _selectedGradientKey < colorKeys.Count)
            {
                float time = Math.Clamp((mouse.X - colorMin.X) / width, 0f, 1f);
                ParticleGradientKey key = colorKeys[_selectedGradientKey];
                if (MathF.Abs(key.Time - time) > 1e-5f)
                {
                    colorKeys[_selectedGradientKey] = key with { Time = time };
                    changed = true;
                }
            }
            else if (hoveredAlphaBar && _selectedAlphaKey >= 0 && _selectedAlphaKey < alphaKeys.Count)
            {
                float time = Math.Clamp((mouse.X - alphaMin.X) / width, 0f, 1f);
                ParticleGradientAlphaKey key = alphaKeys[_selectedAlphaKey];
                if (MathF.Abs(key.Time - time) > 1e-5f)
                {
                    alphaKeys[_selectedAlphaKey] = key with { Time = time };
                    changed = true;
                }
            }
        }
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            context.History.EndMergeGroup();

        if (_selectedGradientKey >= 0 && _selectedGradientKey < colorKeys.Count)
        {
            Vector4 color = ToVector4(colorKeys[_selectedGradientKey].Color);
            ImGui.SetNextItemWidth(130f);
            if (ImGui.ColorEdit4("##gradientKeyColor", ref color, ImGuiColorEditFlags.AlphaBar))
            {
                colorKeys[_selectedGradientKey] = colorKeys[_selectedGradientKey] with { Color = FromVector4(color) };
                changed = true;
            }
        }
        if (_selectedAlphaKey >= 0 && _selectedAlphaKey < alphaKeys.Count)
        {
            ImGui.SameLine();
            float alpha = alphaKeys[_selectedAlphaKey].Alpha;
            ImGui.SetNextItemWidth(70f);
            if (ImGui.DragFloat("##gradientKeyAlpha", ref alpha, 0.005f, 0f, 1f))
            {
                alphaKeys[_selectedAlphaKey] = alphaKeys[_selectedAlphaKey] with { Alpha = alpha };
                changed = true;
            }
        }

        if (changed)
        {
            colorKeys.Sort(static (left, right) => left.Time.CompareTo(right.Time));
            alphaKeys.Sort(static (left, right) => left.Time.CompareTo(right.Time));
            gradient = _editGradientB
                ? gradient with { MaxKeys = colorKeys, MaxAlphaKeys = alphaKeys }
                : gradient with { Keys = colorKeys, AlphaKeys = alphaKeys };
        }
        return changed;
    }

    private static float AlphaAt(List<ParticleGradientAlphaKey> keys, float time)
    {
        if (keys.Count == 0)
            return 1f;
        if (time <= keys[0].Time)
            return keys[0].Alpha;
        if (time >= keys[^1].Time)
            return keys[^1].Alpha;
        for (int index = 0; index < keys.Count - 1; index++)
        {
            if (keys[index + 1].Time < time)
                continue;
            float span = keys[index + 1].Time - keys[index].Time;
            float t = span <= 1e-6f ? 1f : (time - keys[index].Time) / span;
            return MathUtil.Lerp(keys[index].Alpha, keys[index + 1].Alpha, t);
        }
        return keys[^1].Alpha;
    }

    internal static Vector4 ToVector4(MathColor color) => new(color.R, color.G, color.B, color.A);

    internal static MathColor FromVector4(Vector4 color) => new(color.X, color.Y, color.Z, color.W);

    internal static uint ToColorU32(MathColor color)
    {
        byte r = (byte)Math.Clamp(color.R * 255f, 0f, 255f);
        byte g = (byte)Math.Clamp(color.G * 255f, 0f, 255f);
        byte b = (byte)Math.Clamp(color.B * 255f, 0f, 255f);
        byte a = (byte)Math.Clamp(color.A * 255f, 0f, 255f);
        return (uint)((a << 24) | (b << 16) | (g << 8) | r);
    }
}