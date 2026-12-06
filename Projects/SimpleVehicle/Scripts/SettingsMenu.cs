using System.Globalization;
using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;

public sealed class SettingsMenu : ScriptBehaviour
{
    private enum ControlKind { Choice, Toggle, Range }

    private sealed record Setting(string Label, ControlKind Kind, Func<float> Read, Action<float> Write,
        Func<float, string> Format, float Minimum, float Maximum, float Step = 1f);

    private const string GameplayHud = "GameplayHud";
    private const string SettingsLayer = "SettingsLayer";
    private const float AnimationDuration = 0.24f;
    private const float PanelWidth = 960f;
    private const float PanelHeight = 550f;
    private const float ViewportInset = 16f;
    private const float CategoryLeft = 28f;
    private const float CategoryWidth = 116f;
    private const float FirstRowY = 145f;
    private const float RowHeight = 33f;
    private const int RowSlots = 10;
    private const float TrackLeft = 407f;
    private const float TrackWidth = 130f;

    private static readonly string[] PresetNames = ["Low", "Medium", "High", "Ultra"];
    private static readonly string[] ShadowModes = ["Off", "Cascaded", "Ray traced"];
    private static readonly string[] GiModes = ["Off", "SSGI", "Ray traced"];
    private static readonly string[] AntialiasingModes =
        ["Off", "TAA", "FXAA", "SMAA", "MSAA 4×", "MSAA 2×", "MSAA 8×", "MSAA 16×", "SMAA T2x"];
    private static readonly int[] ShadowResolutions = [512, 1024, 2048, 4096];

    private static readonly string[] TabNames = ["Graphics", "Shadows", "Lighting", "Display", "Geometry"];

    private static readonly string[] SectionNames =
        ["Rendering and ray tracing", "Directional shadows", "Indirect lighting", "Screen and edges", "Mesh detail"];

    private static readonly Dictionary<string, string> Descriptions = new()
    {
        ["Quality preset"] = "Adjust several rendering settings together. Use this to quickly change the balance between detail and frame rate.",
        ["Ray tracing"] = "Switch between ray tracing and its fallbacks: cascaded shadows, SSGI and environment reflections.",
        ["RT reflections"] = "Show the surroundings in reflective surfaces such as the car body, windows and wet road.",
        ["Reflection strength"] = "Adjust the contribution of ray-traced reflections to the final image.",
        ["Samples"] = "Increase the number of rays per pixel. More samples reduce noise at a higher GPU cost.",
        ["Resolution scale"] = "Set the internal resolution of ray-traced effects relative to the game view.",
        ["Adaptive quality"] = "Adjust ray-tracing workload automatically as GPU frame time changes.",
        ["Shadow quality"] = "Adjust sampling quality for ray-traced shadows.",
        ["Reflection quality"] = "Adjust sampling quality for ray-traced reflections.",
        ["GI quality"] = "Adjust sampling quality for ray-traced indirect lighting.",
        ["Shadow mode"] = "Choose how the directional light casts shadows from the car and surroundings.",
        ["Intensity"] = "Set how dark shadows appear in direct light.",
        ["Resolution"] = "Increase the detail of cascaded shadow maps. Larger maps use more GPU memory.",
        ["Distance"] = "Set how far from the camera cascaded shadows remain visible.",
        ["Global illumination"] = "Choose how reflected light brightens surfaces in the scene.",
        ["SSGI intensity"] = "Set the strength of bounced light in screen-space global illumination.",
        ["SSGI radius"] = "Set how far screen-space global illumination searches for nearby surfaces.",
        ["Antialiasing"] = "Smooth jagged edges on the car, road markings and distant objects.",
        ["SMAA quality"] = "Adjust edge detection and smoothing when using an SMAA mode.",
        ["Exposure"] = "Adjust the overall brightness of the game view.",
        ["Geometry detail (px/edge)"] = "Lower values keep fine geometry visible at greater distances.",
        ["Virtualized geometry"] = "Select visible clusters based on their projected size instead of drawing the full source mesh.",
        ["Full detail distance"] = "Keep the finest available clusters inside this distance.",
        ["Tessellation"] = "Enable mesh tessellation settings and displacement on materials with height maps.",
        ["Dicing rate"] = "Increase subdivision density for tessellated meshes. Changes rebuild mesh clusters.",
    };

    public KeyCode ToggleKey = KeyCode.Escape;

    private UIDocument? _document;
    private Setting[][] _categories = [];
    private CursorMode _previousCursorMode;
    private bool _open;
    private bool _shown;
    private float _progress;
    private bool _pointerDown;
    private bool _displayedRayTracing;
    private int _dragSlot = -1;
    private int _category;
    private int _selectedRow;
    private int _preset = -1;

    private static bool RayTracingActive => Quality.IsRayTracingAvailable && Quality.RayTracingEnabled;

    private ReadOnlySpan<Setting> VisibleRows => _category == 0 && !RayTracingActive
        ? _categories[0].AsSpan(0, 2)
        : _categories[_category];

    public override void OnStart()
    {
        _document = Owner.GetComponent<UIDocument>() ?? Find("HUD")?.GetComponent<UIDocument>();
        _categories = BuildCategories();
    }

    public override void OnUpdate()
    {
        if (_document is not { } document)
            return;
        if (Input.IsKeyPressed(ToggleKey) && (_shown || document.HasElement(SettingsLayer)))
            SetOpen(!_open);
        if (!_shown)
            return;
        Animate(document);
        if (_open && _progress >= 0.5f)
        {
            if (_displayedRayTracing != RayTracingActive)
            {
                _dragSlot = -1;
                PopulateCategory(document);
            }
            UpdateKeyboard(document);
            UpdatePointer(document);
        }
    }

    public override void OnDisable()
    {
        if (_shown)
        {
            Input.CursorMode = _previousCursorMode;
            Input.CursorCaptureSuppressed = false;
        }
        _open = _shown = _pointerDown = false;
        _progress = 0f;
        _dragSlot = -1;
        if (_document is not { } document)
            return;
        document.SetVisible(SettingsLayer, false);
        document.SetOpacity(SettingsLayer, 0f);
        document.SetOpacity(GameplayHud, 1f);
        document.SetVisible(GameplayHud, true);
    }

    private void SetOpen(bool open)
    {
        UIDocument document = _document!;
        _open = open;
        _dragSlot = -1;
        _pointerDown = Input.IsMouseDown(MouseButton.Left);
        if (open && !_shown)
        {
            _shown = true;
            _previousCursorMode = Input.CursorMode;
            Input.CursorCaptureSuppressed = true;
            Input.SetCursorLocked(false);
            PopulateCategory(document);
            document.SetOpacity(SettingsLayer, 0f);
            document.SetVisible(SettingsLayer, true);
        }
        document.SetVisible(GameplayHud, !open || _progress < 1f);
        document.RequestSmoothFrames(AnimationDuration + 0.1f);
    }

    private void Animate(UIDocument document)
    {
        float target = _open ? 1f : 0f;
        if (_progress != target)
        {
            float step = MathF.Max(Time.UnscaledDeltaTime, 0f) / AnimationDuration;
            _progress = Math.Clamp(_progress + (_open ? step : -step), 0f, 1f);
            float eased = _progress * _progress * (3f - 2f * _progress);
            document.SetOpacity(SettingsLayer, eased);
            document.SetOpacity(GameplayHud, 1f - eased);
            if (_progress == 1f)
                document.SetVisible(GameplayHud, false);
        }
        if (!_open && _progress == 0f)
        {
            document.SetVisible(SettingsLayer, false);
            _shown = false;
            Input.CursorMode = _previousCursorMode;
            Input.CursorCaptureSuppressed = false;
        }
    }

    private void UpdateKeyboard(UIDocument document)
    {
        if (Input.IsKeyPressed(KeyCode.Tab))
        {
            int direction = Input.IsKeyDown(KeyCode.LeftShift) || Input.IsKeyDown(KeyCode.RightShift) ? -1 : 1;
            SelectCategory(document, (_category + direction + _categories.Length) % _categories.Length);
        }

        ReadOnlySpan<Setting> rows = VisibleRows;
        int rowDirection = Input.IsKeyPressed(KeyCode.Up) ? -1 : Input.IsKeyPressed(KeyCode.Down) ? 1 : 0;
        if (rowDirection != 0)
            SelectRow(document, (_selectedRow + rowDirection + rows.Length) % rows.Length);

        int directionX = Input.IsKeyPressed(KeyCode.Left) ? -1 : Input.IsKeyPressed(KeyCode.Right) ? 1 : 0;
        if (directionX == 0)
            return;
        Setting row = rows[_selectedRow];
        switch (row.Kind)
        {
            case ControlKind.Choice:
                StepChoice(_selectedRow, directionX);
                break;
            case ControlKind.Toggle:
                SetValue(_selectedRow, directionX > 0 ? 1f : 0f);
                break;
            case ControlKind.Range:
                SetValue(_selectedRow, Math.Clamp(row.Read() + directionX * row.Step, row.Minimum, row.Maximum));
                break;
        }
    }

    private void SelectCategory(UIDocument document, int category)
    {
        if (_category == category)
            return;
        _category = category;
        _selectedRow = 0;
        _dragSlot = -1;
        PopulateCategory(document);
    }

    private void SelectRow(UIDocument document, int slot)
    {
        _selectedRow = slot;
        RefreshDetail(document);
    }

    private void RefreshDetail(UIDocument document)
    {
        ReadOnlySpan<Setting> rows = VisibleRows;
        Setting row = rows[_selectedRow];
        document.SetPosition("FocusRow", CategoryLeft, FirstRowY + _selectedRow * RowHeight);
        document.SetText("DetailTitle", row.Label);
        document.SetText("DetailText", Descriptions[row.Label]);
        document.SetText("RowCounter", $"{_selectedRow + 1} / {rows.Length}");
    }

    private void UpdatePointer(UIDocument document)
    {
        if (!Input.IsMouseDown(MouseButton.Left))
        {
            _pointerDown = false;
            _dragSlot = -1;
            return;
        }
        if (_progress < 0.5f || (_pointerDown && _dragSlot < 0))
            return;
        if (document.GetActualWidth("HudRoot") is not float width || document.GetActualHeight("HudRoot") is not float height
            || !document.HasPointer || !document.PointerDown)
            return;
        bool pressed = !_pointerDown;
        _pointerDown = true;
        float scale = MathF.Min((width - ViewportInset * 2f) / PanelWidth, (height - ViewportInset * 2f) / PanelHeight);
        if (scale <= 0f)
            return;
        float x = (document.PointerX - width * 0.5f) / scale + PanelWidth * 0.5f;
        float y = (document.PointerY - height * 0.5f) / scale + PanelHeight * 0.5f;
        if (!pressed)
        {
            SetRange(_dragSlot, x);
            return;
        }
        if (y is >= 502f and < 542f && x is >= 834f and < 932f)
        {
            SetOpen(false);
            return;
        }
        if (y is >= 78f and < 112f && x >= CategoryLeft && x < CategoryLeft + _categories.Length * CategoryWidth)
        {
            int category = (int)((x - CategoryLeft) / CategoryWidth);
            SelectCategory(document, category);
            return;
        }
        if (y < FirstRowY || x is < 28f or >= 610f)
            return;
        int slot = (int)((y - FirstRowY) / RowHeight);
        ReadOnlySpan<Setting> rows = VisibleRows;
        if (slot >= rows.Length)
            return;
        SelectRow(document, slot);
        Setting row = rows[slot];
        switch (row.Kind)
        {
            case ControlKind.Toggle when x is >= 553f and < 610f:
                SetValue(slot, 1f - row.Read());
                break;
            case ControlKind.Choice when x is >= 390f and < 426f:
                StepChoice(slot, -1);
                break;
            case ControlKind.Choice when x is >= 566f and < 610f:
                StepChoice(slot, 1);
                break;
            case ControlKind.Range when x >= TrackLeft - 8f && x <= TrackLeft + TrackWidth + 8f:
                _dragSlot = slot;
                SetRange(slot, x);
                break;
        }
    }

    private void StepChoice(int slot, int direction)
    {
        Setting row = _categories[_category][slot];
        float current = row.Read();
        float maximum = !RayTracingActive && slot == 0 && _category is 1 or 2 ? row.Maximum - 1 : row.Maximum;
        float next = current < row.Minimum ? (direction > 0 ? row.Minimum : maximum) : current + direction;
        SetValue(slot, next < row.Minimum ? maximum : next > maximum ? row.Minimum : next);
    }

    private void SetRange(int slot, float x)
    {
        Setting row = _categories[_category][slot];
        float fraction = Math.Clamp((x - TrackLeft) / TrackWidth, 0f, 1f);
        float steps = MathF.Round(fraction * (row.Maximum - row.Minimum) / row.Step);
        SetValue(slot, Math.Clamp(row.Minimum + steps * row.Step, row.Minimum, row.Maximum));
    }

    private void SetValue(int slot, float value)
    {
        Setting row = _categories[_category][slot];
        float previous = row.Read();
        if (MathF.Abs(previous - value) < 1e-5f)
            return;
        row.Write(value);
        if (_category == 0 && slot == 0)
        {
            PopulateCategory(_document!);
            return;
        }
        if (MathF.Abs(previous - row.Read()) >= 1e-5f && _preset >= 0)
        {
            _preset = -1;
            if (_category == 0)
                ShowValue(_document!, 0, _categories[0][0]);
        }
        if (_category == 0 && slot == 1)
        {
            PopulateCategory(_document!);
            return;
        }
        ShowValue(_document!, slot, row);
        RefreshDetail(_document!);
    }

    private void PopulateCategory(UIDocument document)
    {
        _displayedRayTracing = RayTracingActive;
        document.SetPosition("ActiveCategory", CategoryLeft + _category * CategoryWidth, 78f);
        document.SetText("ActiveCategoryLabel", TabNames[_category]);
        document.SetText("SectionTitle", SectionNames[_category]);
        ReadOnlySpan<Setting> rows = VisibleRows;
        for (int slot = 0; slot < RowSlots; slot++)
        {
            bool visible = slot < rows.Length;
            document.SetVisible($"Row{slot}", visible);
            if (!visible)
                continue;
            Setting row = rows[slot];
            document.SetText($"Label{slot}", row.Label);
            document.SetVisible($"Choice{slot}", row.Kind == ControlKind.Choice);
            document.SetVisible($"Toggle{slot}", row.Kind == ControlKind.Toggle);
            document.SetVisible($"Range{slot}", row.Kind == ControlKind.Range);
            ShowValue(document, slot, row);
        }
        _selectedRow = Math.Min(_selectedRow, rows.Length - 1);
        RefreshDetail(document);
    }

    private static void ShowValue(UIDocument document, int slot, Setting row)
    {
        float value = row.Read();
        switch (row.Kind)
        {
            case ControlKind.Choice:
                document.SetText($"ChoiceValue{slot}", row.Format(value));
                break;
            case ControlKind.Toggle:
                document.SetText($"ToggleValue{slot}", row.Format(value));
                document.SetVisible($"ToggleOn{slot}", value > 0f);
                document.SetPosition($"ToggleThumb{slot}", value > 0f ? 586f : 569f, 11f);
                break;
            case ControlKind.Range:
                float width = TrackWidth * Math.Clamp((value - row.Minimum) / (row.Maximum - row.Minimum), 0f, 1f);
                document.SetText($"RangeValue{slot}", row.Format(value));
                document.SetWidth($"RangeFill{slot}", width);
                document.SetPosition($"RangeThumb{slot}", TrackLeft + width - 5f, 12f);
                break;
        }
    }

    private Setting[][] BuildCategories() =>
    [
        [
            Choice("Quality preset", PresetNames, () => _preset, value =>
            {
                Quality.ApplyPreset((QualityPreset)value);
                _preset = value;
            }),
            Toggle("Ray tracing", () => RayTracingActive, value => Quality.RayTracingEnabled = value && Quality.IsRayTracingAvailable),
            Toggle("RT reflections", () => Quality.RayTracingReflectionsEnabled, value => Quality.RayTracingReflectionsEnabled = value),
            Range("Reflection strength", 0f, 1f, 0.01f, () => Quality.RayTracingReflectionStrength,
                value => Quality.RayTracingReflectionStrength = value),
            Range("Samples", 1f, 8f, 1f, () => Quality.RayTracingSamples, value => Quality.RayTracingSamples = (int)value, "0"),
            Range("Resolution scale", 0.25f, 1f, 0.05f, () => Quality.RayTracingResolutionScale,
                value => Quality.RayTracingResolutionScale = value, "0%"),
            Toggle("Adaptive quality", () => Quality.RayTracingAdaptiveQualityEnabled, value => Quality.RayTracingAdaptiveQualityEnabled = value),
            Choice("Shadow quality", PresetNames, () => (int)Quality.RayTracingShadowQuality,
                value => Quality.RayTracingShadowQuality = (QualityPreset)value),
            Choice("Reflection quality", PresetNames, () => (int)Quality.RayTracingReflectionQuality,
                value => Quality.RayTracingReflectionQuality = (QualityPreset)value),
            Choice("GI quality", PresetNames, () => (int)Quality.RayTracingGiQuality,
                value => Quality.RayTracingGiQuality = (QualityPreset)value),
        ],
        [
            Choice("Shadow mode", ShadowModes, () => (int)(!RayTracingActive && Quality.ShadowMode == QualityShadowMode.RayTraced
                ? QualityShadowMode.Cascaded : Quality.ShadowMode), value => Quality.ShadowMode = (QualityShadowMode)value),
            Range("Intensity", 0f, 3f, 0.05f, () => Quality.ShadowIntensity, value => Quality.ShadowIntensity = value),
            new Setting("Resolution", ControlKind.Choice, () => Array.IndexOf(ShadowResolutions, Quality.ShadowResolution),
                value => Quality.ShadowResolution = ShadowResolutions[(int)value],
                _ => Quality.ShadowResolution.ToString(CultureInfo.InvariantCulture), 0f, ShadowResolutions.Length - 1),
            Range("Distance", 20f, 300f, 5f, () => Quality.ShadowDistance, value => Quality.ShadowDistance = value, "0' m'"),
        ],
        [
            Choice("Global illumination", GiModes, () => (int)(!RayTracingActive && Quality.GiMode == QualityGiMode.RayTraced
                ? QualityGiMode.ScreenSpace : Quality.GiMode), value => Quality.GiMode = (QualityGiMode)value),
            Range("SSGI intensity", 0f, 2f, 0.05f, () => Quality.ScreenSpaceGIIntensity, value => Quality.ScreenSpaceGIIntensity = value),
            Range("SSGI radius", 0.5f, 5f, 0.1f, () => Quality.ScreenSpaceGIRadius, value => Quality.ScreenSpaceGIRadius = value, "0.0' m'"),
        ],
        [
            Choice("Antialiasing", AntialiasingModes, () => (int)Quality.Antialiasing, value => Quality.Antialiasing = (QualityAntialiasing)value),
            Choice("SMAA quality", PresetNames, () => (int)Quality.SmaaQuality, value => Quality.SmaaQuality = (QualitySmaaQuality)value),
        ],
        [
            Range("Exposure", 0.25f, 3f, 0.05f, () => Quality.Exposure, value => Quality.Exposure = value),
            Toggle("Virtualized geometry", () => Quality.VirtualizedGeometryEnabled, value => Quality.VirtualizedGeometryEnabled = value),
            Range("Geometry detail (px/edge)", 0.25f, 8f, 0.05f, () => Quality.MaxPixelsPerEdge, value => Quality.MaxPixelsPerEdge = value, "0.00"),
            Range("Full detail distance", 0f, 100f, 1f, () => Quality.VirtualizedGeometry.FullDetailDistance,
                value => Quality.VirtualizedGeometry = Quality.VirtualizedGeometry with { FullDetailDistance = value }, "0' m'"),
            Toggle("Tessellation", () => Quality.VirtualizedGeometry.Tessellation,
                value => Quality.VirtualizedGeometry = Quality.VirtualizedGeometry with { Tessellation = value }),
            Range("Dicing rate", 0.25f, 4f, 0.25f, () => Quality.VirtualizedGeometry.DicingRate,
                value => Quality.VirtualizedGeometry = Quality.VirtualizedGeometry with { DicingRate = value }),
        ],
    ];

    private static Setting Toggle(string label, Func<bool> read, Action<bool> write) => new(label, ControlKind.Toggle,
        () => read() ? 1f : 0f, value => write(value > 0f), value => value > 0f ? "On" : "Off", 0f, 1f);

    private static Setting Range(string label, float minimum, float maximum, float step, Func<float> read, Action<float> write,
        string format = "0.00") => new(label, ControlKind.Range, read, write,
        value => value.ToString(format, CultureInfo.InvariantCulture), minimum, maximum, step);

    private static Setting Choice(string label, string[] options, Func<int> read, Action<int> write) => new(label, ControlKind.Choice,
        () => read(), value => write((int)value), value => value < 0f ? "Custom" : options[(int)value], 0f, options.Length - 1);
}
