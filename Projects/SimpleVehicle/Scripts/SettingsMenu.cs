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
    private const float PanelWidth = 640f;
    private const float PanelHeight = 460f;
    private const float ViewportInset = 16f;
    private const float CategoryLeft = 25f;
    private const float CategoryWidth = 118f;
    private const float FirstRowY = 112f;
    private const float RowHeight = 33f;
    private const int RowSlots = 10;
    private const float TrackLeft = 408f;
    private const float TrackWidth = 132f;

    private static readonly string[] PresetNames = ["Low", "Medium", "High", "Ultra"];
    private static readonly string[] ShadowModes = ["Off", "Cascaded", "Ray traced"];
    private static readonly string[] GiModes = ["Off", "Screen space", "Ray traced"];
    private static readonly string[] AntialiasingModes =
        ["Off", "TAA", "FXAA", "SMAA", "MSAA 4×", "MSAA 2×", "MSAA 8×", "MSAA 16×", "SMAA T2x"];
    private static readonly int[] ShadowResolutions = [512, 1024, 2048, 4096];

    public KeyCode ToggleKey = KeyCode.Escape;

    private UIDocument? _document;
    private Setting[][] _categories = [];
    private CursorMode _previousCursorMode;
    private bool _open;
    private bool _shown;
    private float _progress;
    private bool _pointerDown;
    private int _dragSlot = -1;
    private int _category;
    private int _preset = -1;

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
        if (_open)
            UpdatePointer(document);
    }

    public override void OnDisable()
    {
        if (_shown)
            Input.CursorCaptureSuppressed = false;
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
        float scale = MathF.Min(1f, MathF.Min((width - ViewportInset * 2f) / PanelWidth, (height - ViewportInset * 2f) / PanelHeight));
        if (scale <= 0f)
            return;
        float x = (document.PointerX - width * 0.5f) / scale + PanelWidth * 0.5f;
        float y = (document.PointerY - height * 0.5f) / scale + PanelHeight * 0.5f;
        if (!pressed)
        {
            SetRange(_dragSlot, x);
            return;
        }
        if (y is >= 20f and < 52f && x is >= 564f and < 616f)
        {
            SetOpen(false);
            return;
        }
        if (y is >= 61f and < 98f && x >= CategoryLeft && x < CategoryLeft + _categories.Length * CategoryWidth)
        {
            int category = (int)((x - CategoryLeft) / CategoryWidth);
            if (category != _category)
            {
                _category = category;
                PopulateCategory(document);
            }
            return;
        }
        if (y < FirstRowY)
            return;
        int slot = (int)((y - FirstRowY) / RowHeight);
        Setting[] rows = _categories[_category];
        if (slot >= rows.Length)
            return;
        Setting row = rows[slot];
        switch (row.Kind)
        {
            case ControlKind.Toggle when x is >= 524f and < 614f:
                SetValue(slot, 1f - row.Read());
                break;
            case ControlKind.Choice when x is >= 406f and < 444f:
                StepChoice(slot, -1);
                break;
            case ControlKind.Choice when x is >= 574f and < 614f:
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
        float next = current < row.Minimum ? (direction > 0 ? row.Minimum : row.Maximum) : current + direction;
        SetValue(slot, next < row.Minimum ? row.Maximum : next > row.Maximum ? row.Minimum : next);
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
        ShowValue(_document!, slot, row);
    }

    private void PopulateCategory(UIDocument document)
    {
        document.SetPosition("ActiveCategory", CategoryLeft + _category * CategoryWidth + 30f, 96f);
        Setting[] rows = _categories[_category];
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
                document.SetPosition($"ToggleThumb{slot}", value > 0f ? 597f : 581f, 10f);
                break;
            case ControlKind.Range:
                float width = TrackWidth * Math.Clamp((value - row.Minimum) / (row.Maximum - row.Minimum), 0f, 1f);
                document.SetText($"RangeValue{slot}", row.Format(value));
                document.SetWidth($"RangeFill{slot}", width);
                document.SetPosition($"RangeThumb{slot}", TrackLeft + width - 4.5f, 11.5f);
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
            Toggle("Ray tracing", () => Quality.RayTracingEnabled, value => Quality.RayTracingEnabled = value),
            Toggle("Reflections", () => Quality.RayTracingReflectionsEnabled, value => Quality.RayTracingReflectionsEnabled = value),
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
            Choice("Shadow mode", ShadowModes, () => (int)Quality.ShadowMode, value => Quality.ShadowMode = (QualityShadowMode)value),
            Range("Intensity", 0f, 3f, 0.05f, () => Quality.ShadowIntensity, value => Quality.ShadowIntensity = value),
            new Setting("Resolution", ControlKind.Choice, () => Array.IndexOf(ShadowResolutions, Quality.ShadowResolution),
                value => Quality.ShadowResolution = ShadowResolutions[(int)value],
                _ => Quality.ShadowResolution.ToString(CultureInfo.InvariantCulture), 0f, ShadowResolutions.Length - 1),
            Range("Distance", 20f, 300f, 5f, () => Quality.ShadowDistance, value => Quality.ShadowDistance = value, "0' m'"),
        ],
        [
            Choice("Global illumination", GiModes, () => (int)Quality.GiMode, value => Quality.GiMode = (QualityGiMode)value),
            Range("SSGI intensity", 0f, 2f, 0.05f, () => Quality.ScreenSpaceGIIntensity, value => Quality.ScreenSpaceGIIntensity = value),
            Range("SSGI radius", 0.5f, 5f, 0.1f, () => Quality.ScreenSpaceGIRadius, value => Quality.ScreenSpaceGIRadius = value, "0.0' m'"),
        ],
        [
            Choice("Antialiasing", AntialiasingModes, () => (int)Quality.Antialiasing, value => Quality.Antialiasing = (QualityAntialiasing)value),
            Choice("SMAA quality", PresetNames, () => (int)Quality.SmaaQuality, value => Quality.SmaaQuality = (QualitySmaaQuality)value),
        ],
        [
            Range("Exposure", 0.25f, 3f, 0.05f, () => Quality.Exposure, value => Quality.Exposure = value),
            Range("Geometry detail (px/edge)", 0.5f, 8f, 0.25f, () => Quality.MaxPixelsPerEdge, value => Quality.MaxPixelsPerEdge = value, "0.00"),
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
