using System.Globalization;
using Engine.Animation;
using Engine.Assets;
using Engine.Editor.Documents;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using ImGuiNET;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;

namespace Engine.Editor.Panels;

internal enum ClipCurveComponent
{
    TranslationX,
    TranslationY,
    TranslationZ,
    RotationX,
    RotationY,
    RotationZ,
    ScaleX,
    ScaleY,
    ScaleZ,
}

internal sealed class AnimationTimelinePanel : EditorPanel
{
    private const float SheetHeight = 132f;
    private const float CurveHeight = 200f;
    private const float TrackWidth = 190f;

    private readonly EditorContext _context;
    private readonly EditorIcons _icons;
    private readonly List<(string Name, ISkinPoseTarget Target, string ModelKey)> _targets = [];
    private int _selectedJoint = -1;
    private int _selectedKey = -1;
    private readonly HashSet<int> _selectedKeys = [];
    private bool _dragKey;
    private bool _boxActive;
    private int _dragHandle;
    private NumericsVector2 _boxStart;
    private int _previewTarget = -1;
    private ClipCurveComponent _component = ClipCurveComponent.TranslationY;
    private float _zoom = 1f;
    private float _scrollTime;
    private int _addJoint = -1;

    public AnimationTimelinePanel(EditorContext context, EditorIcons icons)
    {
        _context = context;
        _icons = icons;
    }

    public override string Title => "Animation";

    public override void Draw()
    {
        if (!IsOpen)
            return;
        bool open = IsOpen;
        if (!ImGui.Begin(Title, ref open))
        {
            IsOpen = open;
            ImGui.End();
            return;
        }
        IsOpen = open;
        DrawContent();
        ImGui.End();
    }

    private void DrawContent()
    {
        AnimationClipDocument? document = _context.SelectedClip;
        if (document is null)
        {
            ImGui.TextDisabled("Select a .anim clip in the project browser to edit its keys.");
            return;
        }
        DrawToolbar(document);
        ImGui.Separator();
        DrawPreviewBinding(document);
        ImGui.Separator();
        float available = ImGui.GetContentRegionAvail().Y;
        ImGui.BeginChild("##clipTracks", new NumericsVector2(TrackWidth, available), ImGuiChildFlags.Borders);
        DrawTrackList(document);
        ImGui.EndChild();
        ImGui.SameLine();
        ImGui.BeginChild("##clipSheet", new NumericsVector2(0f, available), ImGuiChildFlags.Borders);
        DrawSheet(document);
        DrawCurve(document);
        ImGui.EndChild();
    }

    private void DrawToolbar(AnimationClipDocument document)
    {
        _icons.Inline(document.IsDirty ? "document" : "material");
        ImGui.TextUnformatted(document.Title);
        ImGui.SameLine();
        if (document.HasExternalConflict)
        {
            if (ImGui.Button("Reload##clip"))
                document.Reload();
            ImGui.SameLine();
            if (ImGui.Button("Overwrite##clip"))
                document.Save(overwriteExternal: true);
        }
        else if (ImGui.Button("Save Clip"))
        {
            document.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"{document.Working.KeyCount} keys / {document.Working.Duration:F2}s / {document.Working.Tracks.Length} tracks");
        bool playing = document.Playing;
        if (playing)
        {
            if (ImGui.Button("Pause"))
                document.Playing = false;
        }
        else if (ImGui.Button("Play"))
        {
            document.Playing = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("|<"))
        {
            document.Playing = false;
            document.PreviewTime = 0f;
        }
        ImGui.SameLine();
        float duration = MathF.Max(document.Working.Duration, 1e-3f);
        float time = document.PreviewTime;
        ImGui.SetNextItemWidth(180f);
        if (ImGui.DragFloat("##clipTime", ref time, duration / 400f, 0f, duration, "%.3f s"))
        {
            document.Playing = false;
            document.PreviewTime = Math.Clamp(time, 0f, duration);
        }
        ImGui.SameLine();
        bool loop = document.Loop;
        if (ImGui.Checkbox("Loop", ref loop))
            document.Loop = loop;
        ImGui.SameLine();
        float speed = document.Speed;
        ImGui.SetNextItemWidth(90f);
        if (ImGui.DragFloat("Speed", ref speed, 0.01f, 0.05f, 4f, "%.2fx"))
            document.Speed = Math.Clamp(speed, 0.05f, 4f);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(90f);
        ImGui.DragFloat("Zoom", ref _zoom, 0.01f, 0.1f, 8f, "%.2fx");
        ImGui.SameLine();
        if (ImGui.Button("Remove redundant keys"))
        {
            document.Edit("Remove Redundant Keys", value => value.RemoveRedundantKeys(), false);
            _selectedKey = -1;
            _selectedKeys.Clear();
        }
        float delta = ImGui.GetIO().DeltaTime;
        if (document.Playing)
        {
            document.Advance(delta);
            document.ApplyPreview();
        }
    }

    private void DrawPreviewBinding(AnimationClipDocument document)
    {
        ImGui.TextDisabled("Preview");
        ImGui.SameLine();
        CollectTargets();
        if (document.PreviewTarget is null && _previewTarget < 0 && _targets.Count > 0)
        {
            _previewTarget = 0;
            if (document.Skeleton is null && _context.ModelAssets is { } modelAssets)
                document.BindSkeleton(modelAssets.GetModelSkeleton(_targets[0].ModelKey));
            document.BindPreviewTarget(_targets[0].Target);
            document.ApplyPreview();
        }
        string current = _previewTarget >= 0 && _previewTarget < _targets.Count ? _targets[_previewTarget].Name : "None";
        ImGui.SetNextItemWidth(220f);
        if (ImGui.BeginCombo("##clipPreview", current))
        {
            if (ImGui.Selectable("None", _previewTarget < 0))
            {
                _previewTarget = -1;
                document.BindPreviewTarget(null);
            }
            for (int index = 0; index < _targets.Count; index++)
            {
                if (!ImGui.Selectable(_targets[index].Name, index == _previewTarget))
                    continue;
                _previewTarget = index;
                if (document.Skeleton is null && _context.ModelAssets is { } assets)
                    document.BindSkeleton(assets.GetModelSkeleton(_targets[index].ModelKey));
                document.BindPreviewTarget(_targets[index].Target);
                document.ApplyPreview();
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button("Apply pose") && _previewTarget >= 0 && _previewTarget < _targets.Count)
        {
            document.BindPreviewTarget(_targets[_previewTarget].Target);
            document.ApplyPreview();
        }
        ImGui.SameLine();
        ImGui.TextDisabled(document.Skeleton is { } skeleton ? $"skeleton {skeleton.Name} ({skeleton.JointCount} joints)" : "no skeleton");
    }

    private void CollectTargets()
    {
        _targets.Clear();
        foreach (GameObject gameObject in _context.Document.Scene.EnumerateHierarchy())
        {
            foreach (Component component in gameObject.Components)
            {
                if (component is not SkinnedMeshRenderer { Enabled: true } renderer)
                    continue;
                _targets.Add((gameObject.Name, renderer, renderer.ModelKey));
            }
        }
        if (_previewTarget >= _targets.Count)
            _previewTarget = -1;
    }

    private void DrawTrackList(AnimationClipDocument document)
    {
        AnimationClipAsset asset = document.Working;
        if (_selectedJoint < 0 && asset.Tracks.Length > 0)
            _selectedJoint = asset.Tracks[0].Joint;
        ImGui.TextDisabled("Joints");
        float listHeight = MathF.Max(60f, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 2f);
        ImGui.BeginChild("##clipJointList", new NumericsVector2(0f, listHeight), ImGuiChildFlags.None);
        foreach (AnimationTrackAsset track in asset.Tracks)
        {
            string label = string.IsNullOrEmpty(track.JointName)
                ? "#" + track.Joint.ToString(CultureInfo.InvariantCulture)
                : track.JointName;
            bool selected = track.Joint == _selectedJoint;
            if (ImGui.Selectable($"{label}  ({track.KeyCount})##joint{track.Joint}", selected))
            {
                _selectedJoint = track.Joint;
                _selectedKey = Math.Clamp(_selectedKey, -1, track.KeyCount - 1);
            }
            if (ImGui.BeginPopupContextItem($"##jointMenu{track.Joint}"))
            {
                if (ImGui.MenuItem("Remove track"))
                {
                    int joint = track.Joint;
                    document.Edit("Remove Track", value => value.RemoveTrack(joint), false);
                    _selectedJoint = -1;
                    _selectedKey = -1;
                }
                ImGui.EndPopup();
            }
        }
        ImGui.EndChild();
        DrawAddTrack(document, asset);
    }

    private void DrawAddTrack(AnimationClipDocument document, AnimationClipAsset asset)
    {
        int jointCount = document.Skeleton?.JointCount ?? 0;
        if (jointCount == 0)
        {
            ImGui.TextDisabled("Bind a skeleton to add tracks.");
            return;
        }
        _addJoint = Math.Clamp(_addJoint, 0, jointCount - 1);
        string name = document.Skeleton!.JointNames[_addJoint];
        ImGui.SetNextItemWidth(TrackWidth - 70f);
        if (ImGui.BeginCombo("##clipAddJoint", name))
        {
            for (int joint = 0; joint < jointCount; joint++)
            {
                if (!ImGui.Selectable(document.Skeleton!.JointNames[joint], joint == _addJoint))
                    continue;
                _addJoint = joint;
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button("Add##clipAddTrack") && asset.TrackFor(_addJoint) is null)
        {
            int joint = _addJoint;
            string jointName = document.Skeleton!.JointNames[joint];
            document.Edit("Add Track", value => value.EnsureTrack(joint, jointName), false);
            _selectedJoint = joint;
        }
    }

    private void DrawSheet(AnimationClipDocument document)
    {
        AnimationClipAsset asset = document.Working;
        float width = MathF.Max(ImGui.GetContentRegionAvail().X, 200f);
        NumericsVector2 origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##clipSheetCanvas", new NumericsVector2(width, SheetHeight));
        NumericsVector2 minimum = ImGui.GetItemRectMin();
        NumericsVector2 maximum = ImGui.GetItemRectMax();
        ImDrawListPtr draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(minimum, maximum, 0xFF1B1E24);

        float duration = MathF.Max(asset.Duration, 1e-3f);
        float pixelsPerSecond = width / duration * _zoom;
        _scrollTime = Math.Clamp(_scrollTime, 0f, MathF.Max(0f, duration - width / pixelsPerSecond));
        float ToX(float time) => minimum.X + (time - _scrollTime) * pixelsPerSecond;
        float ToTime(float x) => _scrollTime + (x - minimum.X) / pixelsPerSecond;

        DrawRuler(draw, minimum, maximum, duration, pixelsPerSecond, ToX);

        AnimationTrackAsset? track = _selectedJoint < 0 ? null : asset.TrackFor(_selectedJoint);
        float rowHeight = 14f;
        float row = minimum.Y + 20f;
        foreach (AnimationTrackAsset candidate in asset.Tracks)
        {
            if (row + rowHeight > maximum.Y)
                break;
            bool selected = ReferenceEquals(candidate, track);
            float center = row + rowHeight * 0.5f;
            for (int index = 0; index < asset.Times.Length; index++)
            {
                float x = ToX(asset.Times[index]);
                if (x < minimum.X - 4f || x > maximum.X + 4f)
                    continue;
                float size = selected ? 4.5f : 2.5f;
                uint color = selected ? 0xFFB7D3FF : 0xFF6E7A8C;
                if (selected && index == _selectedKey)
                    color = 0xFFFFFFFF;
                else if (selected && _selectedKeys.Contains(index))
                    color = 0xFFE8B34A;
                draw.AddRectFilled(new NumericsVector2(x - size, center - size), new NumericsVector2(x + size, center + size), color);
            }
            row += rowHeight;
        }
        if (track is null)
            draw.AddText(minimum + new NumericsVector2(6f, 26f), 0xFF8892A4, "Select a joint on the left to edit its keys.");

        float playheadX = ToX(document.PreviewTime);
        if (playheadX >= minimum.X && playheadX <= maximum.X)
            draw.AddLine(new NumericsVector2(playheadX, minimum.Y), new NumericsVector2(playheadX, maximum.Y), 0xFFFFC46B, 1.5f);

        if (ImGui.IsItemHovered())
        {
            NumericsVector2 mouse = ImGui.GetIO().MousePos;
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                int hit = track is null ? -1 : FindKey(asset, mouse.X, ToX);
                if (hit >= 0)
                {
                    _dragKey = true;
                    _boxActive = false;
                    if (ImGui.GetIO().KeyShift)
                    {
                        if (!_selectedKeys.Add(hit))
                            _selectedKeys.Remove(hit);
                    }
                    else
                    {
                        _selectedKeys.Clear();
                        _selectedKeys.Add(hit);
                    }
                    _selectedKey = hit;
                }
                else
                {
                    _dragKey = false;
                    if (!ImGui.GetIO().KeyShift)
                        _selectedKeys.Clear();
                    _boxStart = mouse;
                    _boxActive = true;
                }
            }
            if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                float time = Math.Clamp(ToTime(mouse.X), 0f, duration);
                document.Edit("Insert Key", value =>
                {
                    int index = value.InsertTime(time);
                    if (_selectedJoint >= 0)
                        value.EnsureTrack(_selectedJoint, JointName(document, _selectedJoint));
                    _ = index;
                }, false);
                document.Playing = false;
                document.PreviewTime = time;
            }
            if (ImGui.IsMouseDragging(ImGuiMouseButton.Middle))
                _scrollTime -= ImGui.GetIO().MouseDelta.X / pixelsPerSecond;
            if (ImGui.IsMouseDragging(ImGuiMouseButton.Left) && _dragKey && _selectedJoint >= 0 && _selectedKey >= 0)
            {
                float time = Math.Clamp(ToTime(mouse.X), 0f, duration);
                int key = _selectedKey;
                int joint = _selectedJoint;
                document.Edit("Move Key", value =>
                {
                    AnimationTrackAsset? target = value.TrackFor(joint);
                    if (target is null)
                        return;
                    value.MoveTime(key, time);
                    _selectedKey = FindClosest(value, time);
                }, true);
                _selectedKeys.Clear();
                if (_selectedKey >= 0)
                    _selectedKeys.Add(_selectedKey);
            }
        }
        if (_boxActive)
        {
            NumericsVector2 mouse = ImGui.GetIO().MousePos;
            draw.AddRectFilled(_boxStart, mouse, 0x33348CFF);
            draw.AddRect(_boxStart, mouse, 0xFF7FB2FF);
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                float left = MathF.Min(_boxStart.X, mouse.X);
                float right = MathF.Max(_boxStart.X, mouse.X);
                _selectedKeys.Clear();
                for (int index = 0; index < asset.Times.Length; index++)
                {
                    float x = ToX(asset.Times[index]);
                    if (x >= left && x <= right)
                        _selectedKeys.Add(index);
                }
                _selectedKey = -1;
                _boxActive = false;
            }
        }
        if (track is not null && ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            ImGui.OpenPopup("##clipKeyMenu");
        }
        if (ImGui.BeginPopup("##clipKeyMenu"))
        {
            if (track is not null)
            {
                if (ImGui.MenuItem("Delete key", _selectedKey >= 0))
                {
                    int key = _selectedKey;
                    document.Edit("Delete Key", value => value.RemoveTime(key), false);
                    _selectedKey = -1;
                    _selectedKeys.Clear();
                }
                if (ImGui.MenuItem("Delete selected keys", _selectedKeys.Count > 0))
                {
                    int[] keys = [.. _selectedKeys];
                    document.Edit("Delete Keys", value =>
                    {
                        Array.Sort(keys);
                        for (int index = keys.Length - 1; index >= 0; index--)
                            value.RemoveTime(keys[index]);
                    }, false);
                    _selectedKey = -1;
                    _selectedKeys.Clear();
                }
                if (ImGui.BeginMenu("Interpolation"))
                {
                    foreach (KeyInterpolation mode in Enum.GetValues<KeyInterpolation>())
                    {
                        if (ImGui.MenuItem(mode.ToString(), _selectedKey >= 0 && track.InterpolationAt(_selectedKey) == mode))
                        {
                            int key = _selectedKey;
                            int joint = _selectedJoint;
                            document.Edit("Set Interpolation", value => value.SetInterpolation(joint, key, mode), false);
                        }
                    }
                    ImGui.EndMenu();
                }
            }
            ImGui.EndPopup();
        }
        DrawKeyInspector(document);
    }

    private string JointName(AnimationClipDocument document, int joint) =>
        document.Skeleton is { } skeleton && joint < skeleton.JointCount ? skeleton.JointNames[joint] : "#" + joint.ToString(CultureInfo.InvariantCulture);

    private static int FindKey(AnimationClipAsset asset, float x, Func<float, float> toX)
    {
        int best = -1;
        float bestDistance = 8f;
        for (int index = 0; index < asset.Times.Length; index++)
        {
            float distance = MathF.Abs(toX(asset.Times[index]) - x);
            if (distance > bestDistance)
                continue;
            bestDistance = distance;
            best = index;
        }
        return best;
    }

    private static int FindClosest(AnimationClipAsset asset, float time)
    {
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int index = 0; index < asset.Times.Length; index++)
        {
            float distance = MathF.Abs(asset.Times[index] - time);
            if (distance >= bestDistance)
                continue;
            bestDistance = distance;
            best = index;
        }
        return best;
    }

    private void DrawRuler(ImDrawListPtr draw, NumericsVector2 minimum, NumericsVector2 maximum, float duration, float pixelsPerSecond, Func<float, float> toX)
    {
        draw.AddRect(minimum, maximum, 0xFF3A3F4A);
        float step = 0.1f;
        while (step * pixelsPerSecond < 42f)
            step *= step < 1f ? 2f : 2.5f;
        for (float time = 0f; time <= duration + 1e-4f; time += step)
        {
            float x = toX(time);
            if (x < minimum.X || x > maximum.X)
                continue;
            draw.AddLine(new NumericsVector2(x, minimum.Y), new NumericsVector2(x, minimum.Y + 7f), 0xFF5A6272);
            draw.AddText(new NumericsVector2(x + 3f, minimum.Y + 2f), 0xFF9AA5B6, time.ToString("0.##", CultureInfo.InvariantCulture) + "s");
        }
    }

    private void DrawKeyInspector(AnimationClipDocument document)
    {
        AnimationClipAsset asset = document.Working;
        AnimationTrackAsset? track = _selectedJoint < 0 ? null : asset.TrackFor(_selectedJoint);
        ImGui.SeparatorText("Key");
        if (track is null || _selectedKey < 0 || _selectedKey >= asset.Times.Length)
        {
            ImGui.TextDisabled("No key selected. Double-click the sheet to insert one.");
            return;
        }
        ImGui.TextDisabled($"{JointName(document, _selectedJoint)} @ {asset.Times[_selectedKey]:F3}s");
        ImGui.SameLine();
        if (ImGui.SmallButton("Delete"))
        {
            int key = _selectedKey;
            document.Edit("Delete Key", value => value.RemoveTime(key), false);
            _selectedKey = -1;
            return;
        }
        ImGui.SameLine();
        KeyInterpolation mode = track.InterpolationAt(_selectedKey);
        ImGui.SetNextItemWidth(120f);
        if (ImGui.BeginCombo("##clipKeyInterp", mode.ToString()))
        {
            foreach (KeyInterpolation candidate in Enum.GetValues<KeyInterpolation>())
            {
                if (!ImGui.Selectable(candidate.ToString(), candidate == mode))
                    continue;
                int key = _selectedKey;
                int joint = _selectedJoint;
                document.Edit("Set Interpolation", value => value.SetInterpolation(joint, key, candidate), false);
            }
            ImGui.EndCombo();
        }
        Vector3 translation = track.Translations[_selectedKey];
        Vector3 rotationYpr = track.Rotations[_selectedKey].ToYawPitchRoll();
        Vector3 rotation = new(rotationYpr.X * MathUtil.RadToDeg, rotationYpr.Y * MathUtil.RadToDeg, rotationYpr.Z * MathUtil.RadToDeg);
        Vector3 scale = track.Scales[_selectedKey];
        NumericsVector3 translationField = new(translation.X, translation.Y, translation.Z);
        NumericsVector3 rotationField = new(rotation.X, rotation.Y, rotation.Z);
        NumericsVector3 scaleField = new(scale.X, scale.Y, scale.Z);
        bool changed = false;
        changed |= ImGui.DragFloat3("Position", ref translationField, 0.01f);
        changed |= ImGui.DragFloat3("Rotation", ref rotationField, 0.5f);
        changed |= ImGui.DragFloat3("Scale", ref scaleField, 0.01f);
        DrawTangentFields(document, track, _selectedKey);
        if (!changed)
            return;
        int keyIndex = _selectedKey;
        int jointIndex = _selectedJoint;
        Vector3 nextTranslation = new(translationField.X, translationField.Y, translationField.Z);
        Vector3 nextScale = new(scaleField.X, scaleField.Y, scaleField.Z);
        Vector3 nextRotation = new(rotationField.X * MathUtil.DegToRad, rotationField.Y * MathUtil.DegToRad, rotationField.Z * MathUtil.DegToRad);
        Quaternion rotationValue = Quaternion.FromYawPitchRoll(nextRotation.X, nextRotation.Y, nextRotation.Z);
        document.Edit("Set Key", value => value.SetKey(jointIndex, keyIndex, nextTranslation, rotationValue, nextScale), true);
    }

    private void DrawTangentFields(AnimationClipDocument document, AnimationTrackAsset track, int key)
    {
        bool usesTangents = _component is ClipCurveComponent.TranslationX or ClipCurveComponent.TranslationY or ClipCurveComponent.TranslationZ
            or ClipCurveComponent.ScaleX or ClipCurveComponent.ScaleY or ClipCurveComponent.ScaleZ;
        if (!usesTangents || track.InterpolationAt(key) != KeyInterpolation.Cubic)
            return;
        ImGui.TextDisabled($"Tangents ({_component}) per segment");
        ImGui.SameLine();
        if (!track.HasTangents && ImGui.SmallButton("Enable tangents"))
        {
            int joint = _selectedJoint;
            int index = key;
            document.Edit("Enable Tangents", value => value.TrackFor(joint)?.EnsureTangents(), false);
            return;
        }
        if (!track.HasTangents)
            return;
        Vector3 inTangent = track.TangentAt(key, outgoing: false);
        Vector3 outTangent = track.TangentAt(key, outgoing: true);
        float inValue = TangentComponent(inTangent);
        float outValue = TangentComponent(outTangent);
        ImGui.SetNextItemWidth(110f);
        if (ImGui.DragFloat("In##clipTangentIn", ref inValue, 0.01f, float.MinValue, float.MaxValue, "%.3f"))
        {
            int joint = _selectedJoint;
            int index = key;
            document.Edit("Set In Tangent", value => SetTangentComponent(value.TrackFor(joint), index, outgoing: false, inValue), true);
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f);
        if (ImGui.DragFloat("Out##clipTangentOut", ref outValue, 0.01f, float.MinValue, float.MaxValue, "%.3f"))
        {
            int joint = _selectedJoint;
            int index = key;
            document.Edit("Set Out Tangent", value => SetTangentComponent(value.TrackFor(joint), index, outgoing: true, outValue), true);
        }
    }

    private float TangentComponent(Vector3 tangent) => _component switch
    {
        ClipCurveComponent.TranslationX or ClipCurveComponent.ScaleX => tangent.X,
        ClipCurveComponent.TranslationY or ClipCurveComponent.ScaleY => tangent.Y,
        ClipCurveComponent.TranslationZ or ClipCurveComponent.ScaleZ => tangent.Z,
        _ => tangent.X,
    };

    private void SetTangentComponent(AnimationTrackAsset? track, int key, bool outgoing, float value)
    {
        if (track is null)
            return;
        Vector3 tangent = track.TangentAt(key, outgoing);
        switch (_component)
        {
            case ClipCurveComponent.TranslationX:
            case ClipCurveComponent.ScaleX:
                tangent.X = value;
                break;
            case ClipCurveComponent.TranslationY:
            case ClipCurveComponent.ScaleY:
                tangent.Y = value;
                break;
            default:
                tangent.Z = value;
                break;
        }
        track.SetTangent(key, outgoing, tangent);
    }

    private void DrawCurve(AnimationClipDocument document)
    {
        AnimationClipAsset asset = document.Working;
        AnimationTrackAsset? track = _selectedJoint < 0 ? null : asset.TrackFor(_selectedJoint);
        ImGui.SeparatorText("Curve");
        ImGui.SetNextItemWidth(150f);
        if (ImGui.BeginCombo("##clipComponent", _component.ToString()))
        {
            foreach (ClipCurveComponent component in Enum.GetValues<ClipCurveComponent>())
            {
                if (ImGui.Selectable(component.ToString(), component == _component))
                    _component = component;
            }
            ImGui.EndCombo();
        }
        if (track is null || asset.Times.Length < 2)
        {
            ImGui.TextDisabled("Select a joint with at least two keys to plot its curve.");
            return;
        }
        float width = MathF.Max(ImGui.GetContentRegionAvail().X, 200f);
        NumericsVector2 origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##clipCurveCanvas", new NumericsVector2(width, CurveHeight));
        NumericsVector2 minimum = ImGui.GetItemRectMin();
        NumericsVector2 maximum = ImGui.GetItemRectMax();
        ImDrawListPtr draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(minimum, maximum, 0xFF15181D);
        draw.AddRect(minimum, maximum, 0xFF3A3F4A);
        float duration = MathF.Max(asset.Duration, 1e-3f);
        float pixelsPerSecond = width / duration * _zoom;
        float ToX(float time) => minimum.X + (time - _scrollTime) * pixelsPerSecond;
        float ToTime(float x) => _scrollTime + (x - minimum.X) / pixelsPerSecond;

        JointTrack jointTrack = track.ToJointTrack();
        float minimumValue = float.MaxValue;
        float maximumValue = float.MinValue;
        int samples = Math.Clamp((int)width, 16, 1024);
        Span<float> values = samples <= 1024 ? stackalloc float[samples] : new float[samples];
        for (int index = 0; index < samples; index++)
        {
            float time = duration * index / (samples - 1);
            AnimationSampler.FindSegment(asset.Times, time, out int keyIndex, out float alpha);
            jointTrack.Sample(Math.Min(keyIndex, jointTrack.KeyCount - 1), alpha, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
            float value = Component(translation, rotation.ToYawPitchRoll(), scale);
            values[index] = value;
            minimumValue = MathF.Min(minimumValue, value);
            maximumValue = MathF.Max(maximumValue, value);
        }
        if (maximumValue - minimumValue < 1e-4f)
        {
            minimumValue -= 1f;
            maximumValue += 1f;
        }
        float padding = (maximumValue - minimumValue) * 0.1f;
        minimumValue -= padding;
        maximumValue += padding;
        float span = maximumValue - minimumValue;
        float ToY(float value) => maximum.Y - (value - minimumValue) / span * CurveHeight;
        float ToValue(float y) => minimumValue + (maximum.Y - y) / CurveHeight * span;

        NumericsVector2 previous = new(ToX(0f), ToY(values[0]));
        for (int index = 1; index < samples; index++)
        {
            float time = duration * index / (samples - 1);
            NumericsVector2 point = new(ToX(time), ToY(values[index]));
            draw.AddLine(previous, point, 0xFF7FB2FF, 1.5f);
            previous = point;
        }
        int hovered = -1;
        NumericsVector2 mouse = ImGui.GetIO().MousePos;
        float handleKeyValue = 0f;
        float outHandleSpan = 0f;
        float inHandleSpan = 0f;
        NumericsVector2? outHandle = null;
        NumericsVector2? inHandle = null;
        for (int index = 0; index < asset.Times.Length; index++)
        {
            AnimationSampler.FindSegment(asset.Times, asset.Times[index], out int keyIndex, out float alpha);
            jointTrack.Sample(Math.Min(keyIndex, jointTrack.KeyCount - 1), alpha, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
            float keyValue = Component(translation, rotation.ToYawPitchRoll(), scale);
            NumericsVector2 point = new(ToX(asset.Times[index]), ToY(keyValue));
            if ((point - mouse).Length() < 7f)
                hovered = index;
            bool selected = index == _selectedKey;
            draw.AddCircleFilled(point, selected ? 4.5f : 3.5f, selected ? 0xFFFFFFFF : 0xFF9CC4FF);
            if (!selected || !track.HasTangents || !ComponentUsesTangents() || track.InterpolationAt(index) != KeyInterpolation.Cubic)
                continue;
            handleKeyValue = keyValue;
            if (index + 1 < asset.Times.Length)
            {
                outHandleSpan = asset.Times[index + 1] - asset.Times[index];
                NumericsVector2 handle = new(ToX(asset.Times[index] + outHandleSpan * 0.25f),
                    ToY(keyValue + 0.25f * TangentComponent(track.TangentAt(index, outgoing: true))));
                draw.AddLine(point, handle, 0xFF5E8FD6, 1f);
                draw.AddRectFilled(handle - new NumericsVector2(3f, 3f), handle + new NumericsVector2(3f, 3f), 0xFF7FB2FF);
                outHandle = handle;
            }
            if (index > 0)
            {
                inHandleSpan = asset.Times[index] - asset.Times[index - 1];
                NumericsVector2 handle = new(ToX(asset.Times[index] - inHandleSpan * 0.25f),
                    ToY(keyValue - 0.25f * TangentComponent(track.TangentAt(index, outgoing: false))));
                draw.AddLine(point, handle, 0xFFB08430, 1f);
                draw.AddRectFilled(handle - new NumericsVector2(3f, 3f), handle + new NumericsVector2(3f, 3f), 0xFFE8B34A);
                inHandle = handle;
            }
        }
        float playheadX = ToX(document.PreviewTime);
        if (playheadX >= minimum.X && playheadX <= maximum.X)
            draw.AddLine(new NumericsVector2(playheadX, minimum.Y), new NumericsVector2(playheadX, maximum.Y), 0xFFFFC46B, 1.5f);
        if (!ImGui.IsItemHovered())
            return;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (outHandle is { } outPoint && (outPoint - mouse).Length() < 7f)
                _dragHandle = 1;
            else if (inHandle is { } inPoint && (inPoint - mouse).Length() < 7f)
                _dragHandle = -1;
            else
                _dragHandle = 0;
        }
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            _dragHandle = 0;
        if (_dragHandle != 0 && _selectedKey >= 0 && _selectedKey < asset.Times.Length && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            float handleSpan = _dragHandle > 0 ? outHandleSpan : inHandleSpan;
            if (handleSpan > 1e-6f)
            {
                float value = ToValue(mouse.Y);
                float slope = _dragHandle > 0 ? (value - handleKeyValue) / 0.25f : (handleKeyValue - value) / 0.25f;
                int key = _selectedKey;
                int joint = _selectedJoint;
                bool outgoing = _dragHandle > 0;
                document.Edit("Set Tangent", value2 => SetTangentComponent(value2.TrackFor(joint), key, outgoing, slope), true);
            }
        }
        else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && hovered >= 0)
        {
            _selectedKey = hovered;
            _selectedKeys.Clear();
            _selectedKeys.Add(hovered);
        }
        if (_dragHandle == 0 && ImGui.IsMouseDragging(ImGuiMouseButton.Left) && _selectedKey >= 0 && _selectedKey < asset.Times.Length)
        {
            float value = ToValue(mouse.Y);
            float time = ToTime(mouse.X);
            int key = _selectedKey;
            int joint = _selectedJoint;
            document.Edit("Set Key", target =>
            {
                AnimationTrackAsset? edited = target.TrackFor(joint);
                if (edited is null || key >= edited.KeyCount)
                    return;
                Vector3 translation = edited.Translations[key];
                Vector3 rotation = edited.Rotations[key].ToYawPitchRoll();
                Vector3 scale = edited.Scales[key];
                Apply(ref translation, ref rotation, ref scale, value);
                target.SetKey(joint, key, translation, Quaternion.FromYawPitchRoll(rotation.X, rotation.Y, rotation.Z), scale);
                target.MoveTime(key, Math.Clamp(time, 0f, duration));
            }, true);
        }
    }

    private bool ComponentUsesTangents() =>
        _component is ClipCurveComponent.TranslationX or ClipCurveComponent.TranslationY or ClipCurveComponent.TranslationZ
            or ClipCurveComponent.ScaleX or ClipCurveComponent.ScaleY or ClipCurveComponent.ScaleZ;

    private float Component(Vector3 translation, Vector3 rotation, Vector3 scale) => _component switch
    {
        ClipCurveComponent.TranslationX => translation.X,
        ClipCurveComponent.TranslationY => translation.Y,
        ClipCurveComponent.TranslationZ => translation.Z,
        ClipCurveComponent.RotationX => rotation.X,
        ClipCurveComponent.RotationY => rotation.Y,
        ClipCurveComponent.RotationZ => rotation.Z,
        ClipCurveComponent.ScaleX => scale.X,
        ClipCurveComponent.ScaleY => scale.Y,
        _ => scale.Z,
    };

    private void Apply(ref Vector3 translation, ref Vector3 rotation, ref Vector3 scale, float value)
    {
        switch (_component)
        {
            case ClipCurveComponent.TranslationX:
                translation.X = value;
                break;
            case ClipCurveComponent.TranslationY:
                translation.Y = value;
                break;
            case ClipCurveComponent.TranslationZ:
                translation.Z = value;
                break;
            case ClipCurveComponent.RotationX:
                rotation.X = value;
                break;
            case ClipCurveComponent.RotationY:
                rotation.Y = value;
                break;
            case ClipCurveComponent.RotationZ:
                rotation.Z = value;
                break;
            case ClipCurveComponent.ScaleX:
                scale.X = value;
                break;
            case ClipCurveComponent.ScaleY:
                scale.Y = value;
                break;
            default:
                scale.Z = value;
                break;
        }
    }
}
