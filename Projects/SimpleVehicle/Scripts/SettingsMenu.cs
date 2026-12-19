using System.Globalization;
using System.IO;
using Engine.Platform;
using System.Collections.Generic;
using Engine.Scene;
using Engine.Scripting;

public sealed class SettingsMenu : ScriptBehaviour
{
    [InspectorAssetDrop("InputActions")]
    public AssetReference InputActions;
    public bool ToggleWithMenuAction = true;

    private enum ControlKind { Choice, Toggle, Range, Binding, Text }

    private sealed record Setting(string Label, ControlKind Kind, Func<float> Read, Action<float> Write,
        Func<float, string> Format, float Minimum, float Maximum, float Step = 1f)
    {
        public string? Action { get; init; }
        public int BindingIndex { get; init; }
    }

    private sealed record InputPage(string Title, Setting[] Rows);
    internal sealed record BindingRow(string Label, string Value);

    private const string SettingsLayer = "SettingsLayer";
    private const string InputBindings = "InputBindings";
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

    private readonly VehicleSelection _vehicleSelection = new();
    private static readonly string[] PresetNames = ["Low", "Medium", "High", "Ultra"];
    private static readonly string[] ShadowModes = ["Off", "Cascaded", "Ray traced"];
    private static readonly string[] ReflectionModes = ["Off", "SSR", "Ray traced"];
    private static readonly string[] AmbientOcclusionModes = ["Off", "SSAO", "Ray traced"];
    private static readonly string[] GiModes = ["Off", "SSGI", "Ray traced"];
    private static readonly string[] AntialiasingModes =
        ["Off", "TAA", "FXAA", "SMAA", "MSAA 4×", "MSAA 2×", "MSAA 8×", "MSAA 16×", "SMAA T2x"];
    private static readonly int[] ShadowResolutions = [512, 1024, 2048, 4096];
    private string _username = Preferences.GetString("Username", "Player");
    private readonly HashSet<KeyCode> _previousKeys = [];

    private static readonly string[] TabNames = ["Graphics", "Audio", "Input", "Upscaling", "Online"];
    private static readonly string[] UpscalePresets = ["Quality", "Balanced", "Performance", "Ultra Performance", "Native AA"];
    private static readonly (QualityFrameGeneration Mode, string Label)[] FrameGenerationLabels =
    [
        (QualityFrameGeneration.Off, "Off"),
        (QualityFrameGeneration.Dlss, "DLSS 2×"),
        (QualityFrameGeneration.Fsr, "FSR 2×"),
        (QualityFrameGeneration.Dlss3X, "DLSS 3×"),
        (QualityFrameGeneration.Dlss4X, "DLSS 4×"),
        (QualityFrameGeneration.DlssDynamic, "DLSS Dynamic"),
        (QualityFrameGeneration.Dlss5X, "DLSS 5×"),
        (QualityFrameGeneration.Dlss6X, "DLSS 6×"),
    ];

    private static readonly Dictionary<string, string> Descriptions = new()
    {
        ["Username"] = "Type a name and press Enter to save.",
        ["Vehicle"] = "Choose the car to spawn when entering a session.",
        ["Quality preset"] = "Adjust several rendering settings together. Use this to quickly change the balance between detail and frame rate.",
        ["Ray tracing"] = "Switch ray tracing features and sampling quality.",
        ["Reflections"] = "Choose one reflection method: off, screen-space reflections or ray-traced reflections.",
        ["Reflection strength"] = "Adjust the contribution of ray-traced reflections to the final image.",
        ["SSR intensity"] = "Set the strength of screen-space reflections.",
        ["SSR distance"] = "Set how far screen-space rays search for a hit.",
        ["SSR thickness"] = "Set the depth tolerance used to confirm screen-space hits.",
        ["SSR steps"] = "Set the maximum number of screen-space ray steps.",
        ["SSR roughness"] = "Limit screen-space reflections to surfaces below this roughness.",
        ["Ambient occlusion"] = "Choose one ambient occlusion method: off, screen-space SSAO or ray-traced RTAO.",
        ["SSAO intensity"] = "Set the strength of screen-space ambient occlusion.",
        ["SSAO radius"] = "Set the world-space sampling radius for screen-space ambient occlusion.",
        ["SSAO samples"] = "Set the number of hemisphere samples per pixel for SSAO.",
        ["RTAO intensity"] = "Set the strength of ray-traced ambient occlusion.",
        ["RTAO radius"] = "Set the maximum ray distance for ray-traced ambient occlusion.",
        ["RTAO samples"] = "Set the number of occlusion rays traced per pixel for RTAO.",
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
        ["Clouds"] = "Enable or disable volumetric clouds.",
        ["Exposure"] = "Adjust the overall brightness of the game view.",
        ["Geometry detail (px/edge)"] = "Lower values keep fine geometry visible at greater distances.",
        ["Virtualized geometry"] = "Select visible clusters based on their projected size instead of drawing the full source mesh.",
        ["Full detail distance"] = "Keep the finest available clusters inside this distance.",
        ["Tessellation"] = "Enable mesh tessellation settings and displacement on materials with height maps.",
        ["Dicing rate"] = "Increase subdivision density for tessellated meshes. Changes rebuild mesh clusters.",
    };

    private UIDocument? _document;
    private Setting[][] _graphics = [];
    private Setting[] _temporal = [];
    private string _temporalSignature = string.Empty;
    private QualityAntialiasing[] _antialiasingOptions = [];
    private Setting[][] _audio = [];
    private InputPage[] _input = [];
    private Setting[] _rows = [];
    private Setting? _capture;
    private string? _inputError;
    private CursorMode _previousCursorMode;
    private bool _previousCursorCaptureSuppressed;
    private bool _open;
    private bool _shown;
    private float _progress;
    private bool _pointerDown;
    private int _dragSlot = -1;
    private int _category;
    private int _scrollOffset;
    private int _selectedRow;
    private int _preset = -1;
    private (QualityUpscaler Upscaler, QualityFrameGeneration Generation, bool Reconstruction) _lastTemporalActivity;

    private static bool RayTracingActive => Quality.IsRayTracingAvailable && Quality.RayTracingEnabled;

    private InputActionAsset Actions => VehicleInput.Get(Scene, InputActions).Actions;

    public bool IsOpen => _shown;

    public void Open()
    {
        if (_document is not null && _document.HasElement(SettingsLayer))
            SetOpen(true);
    }

    public void Close()
    {
        if (_document is not null && _shown)
            SetOpen(false);
    }

    public override void OnStart()
    {
        _document = Owner.GetComponent<UIDocument>() ?? Find("HUD")?.GetComponent<UIDocument>();
        _antialiasingOptions = BuildAntialiasingOptions();
        _graphics = BuildGraphics();
        EnsureTemporalRows();
        LoadAudioPreferences();
    }

    public override void OnUpdate()
    {
        if (_document is not { } document)
            return;
        if (_capture is not null)
        {
            UpdateCapture(document);
            return;
        }
        if (Actions.IsPressed("Menu.Toggle") && (_shown || (ToggleWithMenuAction && document.HasElement(SettingsLayer))))
            SetOpen(!_open);
        if (!_shown)
            return;
        Animate(document);
        if (_category == 3)
        {
            var active = (Quality.ActiveUpscaler, Quality.ActiveFrameGeneration, Quality.RayReconstructionActive);
            if (_lastTemporalActivity != active)
            {
                _lastTemporalActivity = active;
                RefreshDetail(document);
            }
        }
        if (_open && _progress >= 0.5f)
        {
            UpdateKeyboard(document);
            if (_capture is null)
                UpdatePointer(document);
        }
    }

    public override void OnDisable()
    {
        if (_shown)
        {
            Input.CursorMode = _previousCursorMode;
            Input.CursorCaptureSuppressed = _previousCursorCaptureSuppressed;
        }
        _vehicleSelection.Reset();
        _open = _shown = _pointerDown = false;
        _progress = 0f;
        _dragSlot = -1;
        _capture = null;
        if (_document is not { } document)
            return;
        document.SetItemsSource(InputBindings, null);
        document.SetVisible(SettingsLayer, false);
        document.SetOpacity(SettingsLayer, 0f);
    }

    private void SetOpen(bool open)
    {
        UIDocument document = _document!;
        _open = open;
        if (!open)
            _vehicleSelection.Reset();
        _dragSlot = -1;
        _pointerDown = Actions.IsDown("Menu.Pointer");
        if (open && !_shown)
        {
            _shown = true;
            _username = Preferences.GetString("Username", "Player");
            Quality.LoadPreferences();
            LoadAudioPreferences();
            _graphics = BuildGraphics();
            _temporalSignature = string.Empty;
            EnsureTemporalRows();
            _previousCursorMode = Input.CursorMode;
            _previousCursorCaptureSuppressed = Input.CursorCaptureSuppressed;
            Input.CursorCaptureSuppressed = true;
            Input.SetCursorLocked(false);
            _audio = BuildAudio();
            _input = BuildInput();
            PopulateCategory(document);
            document.SetOpacity(SettingsLayer, 0f);
            document.SetVisible(SettingsLayer, true);
        }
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
        }
        if (!_open && _progress == 0f)
        {
            document.SetVisible(SettingsLayer, false);
            _shown = false;
            Input.CursorMode = _previousCursorMode;
            Input.CursorCaptureSuppressed = _previousCursorCaptureSuppressed;
        }
    }

    private void UpdateKeyboard(UIDocument document)
    {
        InputActionAsset actions = Actions;
        if (actions.IsPressed("Menu.Tab"))
        {
            int direction = actions.IsDown("Menu.Reverse") ? -1 : 1;
            SelectCategory(document, (_category + direction + TabNames.Length) % TabNames.Length);
        }

        if (actions.IsPressed("Menu.PreviousPage"))
            SelectRow(document, Math.Max(0, _selectedRow - RowSlots));
        else if (actions.IsPressed("Menu.NextPage"))
            SelectRow(document, Math.Min(_rows.Length - 1, _selectedRow + RowSlots));
        if (_category == 4 && _selectedRow == 0)
            UpdateUsername(document);
        if (_rows.Length == 0)
            return;
        int rowDirection = actions.IsPressed("Menu.Up") ? -1 : actions.IsPressed("Menu.Down") ? 1 : 0;
        if (rowDirection != 0)
            SelectRow(document, (_selectedRow + rowDirection + _rows.Length) % _rows.Length);

        Setting row = _rows[_selectedRow];
        if (row.Kind == ControlKind.Binding && actions.IsPressed("Menu.Confirm"))
            BeginCapture(document, row);
        int directionX = actions.IsPressed("Menu.Left") ? -1 : actions.IsPressed("Menu.Right") ? 1 : 0;
        if (directionX == 0)
            return;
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
        _scrollOffset = 0;
        _selectedRow = 0;
        _dragSlot = -1;
        PopulateCategory(document);
    }

    private void SelectRow(UIDocument document, int index)
    {
        if (_rows.Length == 0)
            return;
        _selectedRow = Math.Clamp(index, 0, _rows.Length - 1);
        _scrollOffset = Math.Clamp(_scrollOffset, Math.Max(0, _selectedRow - RowSlots + 1), _selectedRow);
        PopulateCategory(document);
    }

    private void RefreshDetail(UIDocument document)
    {
        document.SetVisible("FocusRow", _rows.Length > 0);
        if (_rows.Length == 0)
        {
            document.SetText("DetailTitle", string.Empty);
            document.SetText("DetailText", string.Empty);
            document.SetText("RowCounter", string.Empty);
            return;
        }
        Setting row = _rows[_selectedRow];
        document.SetPosition("FocusRow", CategoryLeft, FirstRowY + (_selectedRow - _scrollOffset) * RowHeight);
        document.SetText("DetailTitle", row.Label);
        string detail = row.Kind == ControlKind.Binding
            ? _inputError ?? (_capture is not null ? "Press a key or mouse button. Press the menu key to cancel." : "Click the binding or press Enter to change it.")
            : _category == 1 ? "Adjust the volume from 0% to 100%." : _category == 3 ? DescribeTemporal(row) : Descriptions.GetValueOrDefault(row.Label, string.Empty);
        document.SetText("DetailText", detail);
        document.SetText("RowCounter", $"{_selectedRow + 1} / {_rows.Length}");
    }
    private void UpdatePointer(UIDocument document)
    {
        float scroll = Input.ScrollDelta.Y;
        if (scroll != 0f && _rows.Length > 0)
            SelectRow(document, Math.Clamp(_selectedRow - Math.Sign(scroll), 0, _rows.Length - 1));
        if (!Actions.IsDown("Menu.Pointer"))
        {
            _pointerDown = false;
            _dragSlot = -1;
            return;
        }
        if (_progress < 0.5f || (_pointerDown && _dragSlot < 0))
            return;
        if (document.GetActualWidth("HudRoot") is not float width || document.GetActualHeight("HudRoot") is not float height
            || !document.HasPointer)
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
        if (_category == 2 && _rows.Length > 0 && y is >= 502f and < 542f && x is >= 100f and < 250f)
        {
            string previous = Actions.SerializeOverrides();
            Actions.ResetBindings();
            SaveBindings(previous);
            PopulateCategory(document);
            return;
        }
        if (y is >= 78f and < 112f && x >= CategoryLeft && x < CategoryLeft + TabNames.Length * CategoryWidth)
        {
            int category = (int)((x - CategoryLeft) / CategoryWidth);
            SelectCategory(document, category);
            return;
        }
        if (y < FirstRowY || x is < 28f or >= 610f)
            return;
        int slot = (int)((y - FirstRowY) / RowHeight);
        if (slot >= RowSlots || slot + _scrollOffset >= _rows.Length)
            return;
        slot += _scrollOffset;
        SelectRow(document, slot);
        Setting row = _rows[slot];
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
            case ControlKind.Binding when x is >= 390f and < 610f:
                BeginCapture(document, row);
                break;
        }
    }

    private void StepChoice(int slot, int direction)
    {
        Setting row = _rows[slot];
        if (row.Label == "Vehicle")
        {
            _vehicleSelection.Step(direction);
            PopulateCategory(_document!, row);
            return;
        }
        float current = row.Read();
        float maximum = !RayTracingActive && row.Label is ("Shadow mode" or "Global illumination") ? row.Maximum - 1 : row.Maximum;
        float next = current < row.Minimum ? (direction > 0 ? row.Minimum : maximum) : current + direction;
        int choices = (int)(maximum - row.Minimum) + 1;
        for (int attempt = 0; attempt < choices; attempt++)
        {
            next = next < row.Minimum ? maximum : next > maximum ? row.Minimum : next;
            if (row.Label != "Antialiasing" || Quality.SupportsAntialiasing((QualityAntialiasing)next))
            {
                SetValue(slot, next);
                return;
            }
            next += direction;
        }
    }

    private void SetRange(int slot, float x)
    {
        Setting row = _rows[slot];
        float fraction = Math.Clamp((x - TrackLeft) / TrackWidth, 0f, 1f);
        float steps = MathF.Round(fraction * (row.Maximum - row.Minimum) / row.Step);
        SetValue(slot, Math.Clamp(row.Minimum + steps * row.Step, row.Minimum, row.Maximum));
    }

    private void SetValue(int slot, float value)
    {
        Setting row = _rows[slot];
        float previous = row.Read();
        if (MathF.Abs(previous - value) < 1e-5f)
            return;
        row.Write(value);
        Quality.SavePreferences();
        SaveAudioPreferences();
        if (_category == 0)
        {
            if (row.Label != "Quality preset" && MathF.Abs(previous - row.Read()) >= 1e-5f)
                _preset = -1;
            if (row.Kind != ControlKind.Range)
            {
                PopulateCategory(_document!, row);
                return;
            }
            if (_scrollOffset == 0)
                ShowValue(_document!, 0, _rows[0]);
        }
        if (_category == 3)
        {
            PopulateCategory(_document!, row);
            return;
        }
        ShowValue(_document!, slot - _scrollOffset, row);
        RefreshDetail(_document!);
    }

    private void PopulateCategory(UIDocument document, Setting? selected = null)
    {
        if (_category == 3)
            EnsureTemporalRows();
        _rows = _category switch
        {
            0 => _graphics.SelectMany(rows => rows).Where(IsVisible).ToArray(),
            1 => _audio.SelectMany(rows => rows).ToArray(),
            3 => _temporal,
            4 => [new Setting("Username", ControlKind.Text, () => 0f, _ => { }, _ => _username, 0f, 0f),
                Choice("Vehicle", VehicleCatalog.AvailableNames, () => VehicleCatalog.SelectedIndex, VehicleCatalog.Select)],
            _ => _input.SelectMany(page => page.Rows).ToArray(),
        };
        int index = selected is null ? _selectedRow : Array.IndexOf(_rows, selected);
        _selectedRow = Math.Clamp(index < 0 ? _selectedRow : index, 0, Math.Max(0, _rows.Length - 1));
        _scrollOffset = Math.Clamp(_scrollOffset, Math.Max(0, _selectedRow - RowSlots + 1), _selectedRow);
        document.SetPosition("ActiveCategory", CategoryLeft + _category * CategoryWidth, 78f);
        document.SetText("ActiveCategoryLabel", TabNames[_category]);
        document.SetText("SectionTitle", _category == 2 && _rows.Length == 0 ? "No bindings" : TabNames[_category]);
        document.SetVisible("ResetBindings", _category == 2 && _rows.Length > 0);
        RefreshBindingRows(document);
        for (int slot = 0; slot < RowSlots; slot++)
        {
            bool visible = _category != 2 && slot + _scrollOffset < _rows.Length;
            document.SetVisible($"Row{slot}", visible);
            if (!visible)
                continue;
            Setting row = _rows[slot + _scrollOffset];
            document.SetText($"Label{slot}", row.Label);
            document.SetVisible($"Choice{slot}", row.Kind == ControlKind.Choice);
            document.SetVisible($"Toggle{slot}", row.Kind == ControlKind.Toggle);
            document.SetVisible($"Range{slot}", row.Kind == ControlKind.Range);
            document.SetVisible($"TextInput{slot}", row.Kind == ControlKind.Text);
            ShowValue(document, slot, row);
        }
        if (_category == 4)
            document.SetText("TextValue0", _username);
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

    private static bool IsVisible(Setting row) => row.Label switch
    {
        "Ray tracing" => Quality.IsRayTracingAvailable,
        "Samples" or "Resolution scale" or "Adaptive quality" => RayTracingActive,
        "Reflection strength" or "Reflection quality" => RayTracingActive && Quality.ReflectionMode == QualityReflectionMode.RayTraced,
        "SSR intensity" or "SSR distance" or "SSR thickness" or "SSR steps" or "SSR roughness" => Quality.IsScreenSpaceReflectionsAvailable
            && Quality.ReflectionMode == QualityReflectionMode.ScreenSpace,
        "SSAO intensity" or "SSAO radius" or "SSAO samples" => Quality.IsAmbientOcclusionAvailable
            && (Quality.AmbientOcclusionMode == QualityAmbientOcclusionMode.ScreenSpace
                || (!RayTracingActive && Quality.AmbientOcclusionMode == QualityAmbientOcclusionMode.RayTraced)),
        "RTAO intensity" or "RTAO radius" or "RTAO samples" => RayTracingActive
            && Quality.AmbientOcclusionMode == QualityAmbientOcclusionMode.RayTraced,
        "Shadow quality" => RayTracingActive && Quality.ShadowMode == QualityShadowMode.RayTraced,
        "GI quality" => RayTracingActive && Quality.GiMode == QualityGiMode.RayTraced,
        "Intensity" => Quality.ShadowMode != QualityShadowMode.Off,
        "Resolution" or "Distance" => Quality.ShadowMode == QualityShadowMode.Cascaded
            || (!RayTracingActive && Quality.ShadowMode == QualityShadowMode.RayTraced),
        "SSGI intensity" or "SSGI radius" => Quality.GiMode == QualityGiMode.ScreenSpace
            || (!RayTracingActive && Quality.GiMode == QualityGiMode.RayTraced),
        "SMAA quality" => Quality.EffectiveAntialiasing is QualityAntialiasing.Smaa or QualityAntialiasing.SmaaT2x,
        "Geometry detail (px/edge)" or "Full detail distance" or "Tessellation" => Quality.VirtualizedGeometryEnabled,
        "Dicing rate" => Quality.VirtualizedGeometryEnabled && Quality.VirtualizedGeometry.Tessellation,
        _ => true,
    };

    private void RefreshBindingRows(UIDocument document) => document.SetItemsSource(InputBindings, _category == 2
        ? _rows.Skip(_scrollOffset).Take(RowSlots).Select(row => new BindingRow(row.Label, ReferenceEquals(row, _capture) ? "Press a control…" : row.Format(0f))).ToArray()
        : null);

    private void BeginCapture(UIDocument document, Setting row)
    {
        _capture = row;
        _inputError = null;
        RefreshBindingRows(document);
        RefreshDetail(document);
    }

    private void UpdateCapture(UIDocument document)
    {
        Setting row = _capture!;
        InputActionAsset actions = Actions;
        if (!actions.IsPressed("Menu.Toggle"))
        {
            string? control = InputActionAsset.ReadPressedControl();
            if (control is null)
                return;
            string previous = actions.SerializeOverrides();
            if (actions.TryRebind(row.Action!, row.BindingIndex, control))
                SaveBindings(previous);
        }
        _capture = null;
        _pointerDown = actions.IsDown("Menu.Pointer");
        PopulateCategory(document, row);
    }

    private void SaveBindings(string previous)
    {
        try
        {
            VehicleInput.Get(Scene, InputActions).Save();
            _inputError = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Actions.ApplyOverrides(previous);
            _inputError = $"Could not save bindings. {exception.Message}";
        }
    }

    private void SaveCurrentPreferences()
    {
        if (_category == 1)
            SaveAudioPreferences();
        else
            Quality.SavePreferences();
    }

    private static void LoadAudioPreferences()
    {
        if (Preferences.HasKey("Audio.MasterVolume"))
            Audio.MasterVolume = Preferences.GetFloat("Audio.MasterVolume", Audio.MasterVolume);
        foreach (AudioMixer mixer in Audio.Mixers)
        {
            string key = $"Audio.Mixer.{mixer.Id:N}";
            if (Preferences.HasKey(key))
                mixer.Volume = Preferences.GetFloat(key, mixer.Volume);
        }
    }

    private static void SaveAudioPreferences()
    {
        Preferences.SetFloat("Audio.MasterVolume", Audio.MasterVolume);
        foreach (AudioMixer mixer in Audio.Mixers)
            Preferences.SetFloat($"Audio.Mixer.{mixer.Id:N}", mixer.Volume);
    }

    private static Setting[][] BuildAudio()
    {
        List<Setting> rows =
        [
            Range("Master volume", 0f, 1f, 0.01f, () => Audio.MasterVolume, value => Audio.MasterVolume = value, "0%"),
        ];
        foreach (AudioMixer mixer in Audio.Mixers)
            rows.Add(Range(mixer.Name, 0f, 1f, 0.01f, () => mixer.Volume, value => mixer.Volume = value, "0%"));
        return rows.Chunk(RowSlots).ToArray();
    }

    private InputPage[] BuildInput() =>
    [
        .. BindingPages("Driving", ("Accelerate", "Drive.Forward"), ("Brake / reverse", "Drive.Reverse"),
            ("Steer left", "Drive.Left"), ("Steer right", "Drive.Right"), ("Handbrake", "Drive.Handbrake")),
        .. BindingPages("HUD and radio", ("Toggle minimap", "Hud.Toggle"), ("Radio power", "Radio.Power"), ("Radio selector", "Radio.Select"),
            ("Previous station", "Radio.Previous"), ("Next station", "Radio.Next")),
    ];

    private IEnumerable<InputPage> BindingPages(string title, params (string Label, string Action)[] actions)
    {
        Setting[][] pages = Bindings(actions).Chunk(RowSlots).ToArray();
        return pages.Select((rows, index) => new InputPage(pages.Length > 1 ? $"{title} · {index + 1} / {pages.Length}" : title, rows));
    }

    private IEnumerable<Setting> Bindings((string Label, string Action)[] actions) =>
        actions.SelectMany(action => Actions.GetBindings(action.Action).Select((_, index) =>
            new Setting(index switch { 0 => action.Label, 1 => $"{action.Label} (alternate)", _ => $"{action.Label} (alternate {index})" }, ControlKind.Binding,
                () => 0f, _ => { }, _ => Actions.GetBindings(action.Action)[index], 0f, 0f)
            {
                Action = action.Action,
                BindingIndex = index,
            }));


    private void UpdateUsername(UIDocument document)
    {
        HashSet<KeyCode> current = [.. Input.DownKeys];
        foreach (KeyCode key in current)
        {
            if (_previousKeys.Contains(key))
                continue;
            if (key == KeyCode.Enter)
            {
                SaveUsername();
                continue;
            }
            if (key == KeyCode.Backspace)
            {
                if (_username.Length > 0)
                    _username = _username[..^1];
                continue;
            }
            char character = KeyToCharacter(key, Input.Modifiers.HasFlag(KeyModifiers.Shift));
            if (character != '\0' && _username.Length < 20)
                _username += character;
        }
        _previousKeys.Clear();
        _previousKeys.UnionWith(current);
        document.SetText("TextValue0", _username);
        if (Input.IsKeyPressed(KeyCode.Enter))
            SaveUsername();
    }

    private void SaveUsername()
    {
        try
        {
            Preferences.SetString("Username", _username);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _inputError = $"Could not save username. {exception.Message}";
        }
    }

    private static char KeyToCharacter(KeyCode key, bool shift)
    {
        if (key is >= KeyCode.A and <= KeyCode.Z)
            return (char)((int)key + (shift ? 0 : 32));
        if (key is >= KeyCode.D0 and <= KeyCode.D9)
            return (char)key;
        return key switch
        {
            KeyCode.Space => ' ',
            KeyCode.Minus => '-',
            KeyCode.Period => '.',
            KeyCode.Slash => '/',
            _ => '\0',
        };
    }
    private static QualityAntialiasing[] BuildAntialiasingOptions()
    {
        List<QualityAntialiasing> options = [];
        foreach (QualityAntialiasing mode in Enum.GetValues<QualityAntialiasing>())
            if (Quality.SupportsAntialiasing(mode))
                options.Add(mode);
        return options.Count > 0 ? [.. options] : [QualityAntialiasing.Off];
    }

    private static string AntialiasingName(QualityAntialiasing mode) => AntialiasingModes[Math.Clamp((int)mode, 0, AntialiasingModes.Length - 1)];

    private void EnsureTemporalRows()
    {
        bool dlss = Quality.GetTemporalSupport(QualityTemporalFeature.DlssSuperResolution).Supported;
        bool fsr = Quality.GetTemporalSupport(QualityTemporalFeature.FsrUpscaling).Supported;
        bool reconstruction = Quality.GetTemporalSupport(QualityTemporalFeature.DlssRayReconstruction).Supported;
        List<QualityUpscaler> upscalers = [QualityUpscaler.Native];
        if (dlss)
            upscalers.Add(QualityUpscaler.Dlss);
        if (fsr)
            upscalers.Add(QualityUpscaler.Fsr);
        List<QualityFrameGeneration> generation = [QualityFrameGeneration.Off];
        foreach (var (mode, _) in FrameGenerationLabels)
            if (mode != QualityFrameGeneration.Off && IsFrameGenerationSupported(mode))
                generation.Add(mode);
        if (!upscalers.Contains(Quality.Upscaler))
            Quality.Upscaler = QualityUpscaler.Native;
        if (!generation.Contains(Quality.FrameGeneration))
            Quality.FrameGeneration = QualityFrameGeneration.Off;
        string signature = $"{string.Join(',', upscalers)}|{string.Join(',', generation)}|{reconstruction}|{Quality.Upscaler}";
        if (signature == _temporalSignature)
            return;
        _temporalSignature = signature;
        List<Setting> rows = [];
        if (upscalers.Count > 1)
        {
            QualityUpscaler[] choices = [.. upscalers];
            rows.Add(new Setting("Upscaler", ControlKind.Choice, () => Array.IndexOf(choices, Quality.Upscaler),
                value => Quality.Upscaler = choices[Math.Clamp((int)value, 0, choices.Length - 1)],
                value => UpscalerName(choices[Math.Clamp((int)value, 0, choices.Length - 1)]), 0f, choices.Length - 1));
            rows.Add(Choice("Upscale preset", UpscalePresets, () => (int)Quality.UpscalePreset,
                value => Quality.UpscalePreset = (QualityUpscalePreset)value));
        }
        if (generation.Count > 1)
        {
            QualityFrameGeneration[] choices = [.. generation];
            rows.Add(new Setting("Frame Generation", ControlKind.Choice, () => Array.IndexOf(choices, Quality.FrameGeneration),
                value => Quality.FrameGeneration = choices[Math.Clamp((int)value, 0, choices.Length - 1)],
                value => FrameGenerationLabel(choices[Math.Clamp((int)value, 0, choices.Length - 1)]), 0f, choices.Length - 1));
        }
        if (reconstruction && Quality.Upscaler == QualityUpscaler.Dlss)
            rows.Add(Toggle("Ray Reconstruction", () => Quality.RayReconstructionEnabled, value => Quality.RayReconstructionEnabled = value));
        _temporal = [.. rows];
    }

    private static bool IsFrameGenerationSupported(QualityFrameGeneration mode) => (mode == QualityFrameGeneration.Fsr
        ? Quality.GetTemporalSupport(QualityTemporalFeature.FsrFrameGeneration, mode)
        : Quality.GetTemporalSupport(QualityTemporalFeature.DlssFrameGeneration, mode)).Supported;

    private static string UpscalerName(QualityUpscaler upscaler) => upscaler switch
    {
        QualityUpscaler.Dlss => "DLSS",
        QualityUpscaler.Fsr => "FSR",
        _ => "Native",
    };

    private static string FrameGenerationLabel(QualityFrameGeneration mode)
    {
        foreach (var (candidate, label) in FrameGenerationLabels)
            if (candidate == mode)
                return label;
        return "Off";
    }

    private static string DescribeTemporal(Setting setting)
    {
        switch (setting.Label)
        {
            case "Upscaler":
                if (Quality.Upscaler == QualityUpscaler.Native)
                    return "Renders at the output resolution without a vendor upscaler.";
                var upscaler = Quality.GetTemporalSupport(Quality.Upscaler == QualityUpscaler.Dlss
                    ? QualityTemporalFeature.DlssSuperResolution : QualityTemporalFeature.FsrUpscaling);
                return upscaler.Supported ? "Renders at a lower internal resolution and upscales to the output." : upscaler.Reason;
            case "Upscale preset":
                return "Balance between image quality and performance by changing the internal render resolution.";
            case "Frame Generation":
                if (Quality.FrameGeneration == QualityFrameGeneration.Off)
                    return "Only rendered frames are presented.";
                var support = Quality.GetTemporalSupport(Quality.FrameGeneration == QualityFrameGeneration.Fsr
                    ? QualityTemporalFeature.FsrFrameGeneration : QualityTemporalFeature.DlssFrameGeneration, Quality.FrameGeneration);
                if (support.RequiresRestart)
                    return "Restart the Player to apply this mode.";
                return support.Supported ? "Generated frames raise the presented frame rate." : support.Reason;
            default:
                return Quality.RayReconstructionActive ? "DLSS reconstructs ray-traced reflections."
                    : "Reconstruct ray-traced reflections with DLSS instead of the engine denoiser.";
        }
    }

    private Setting[][] BuildGraphics() =>
    [
        [
            Choice("Quality preset", PresetNames, () => _preset, value =>
            {
                Quality.ApplyPreset((QualityPreset)value);
                _preset = value;
            }),
            Toggle("Ray tracing", () => RayTracingActive, value => Quality.RayTracingEnabled = value && Quality.IsRayTracingAvailable),
            Range("Samples", 1f, 8f, 1f, () => Quality.RayTracingSamples, value => Quality.RayTracingSamples = (int)value, "0"),
            Range("Resolution scale", 0.25f, 1f, 0.05f, () => Quality.RayTracingResolutionScale,
                value => Quality.RayTracingResolutionScale = value, "0%"),
            Toggle("Adaptive quality", () => Quality.RayTracingAdaptiveQualityEnabled, value => Quality.RayTracingAdaptiveQualityEnabled = value),
            Choice("Shadow quality", PresetNames, () => (int)Quality.RayTracingShadowQuality,
                value => Quality.RayTracingShadowQuality = (QualityPreset)value),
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
            Choice("Reflections", ReflectionModes, () => (int)(!RayTracingActive && Quality.ReflectionMode == QualityReflectionMode.RayTraced
                ? QualityReflectionMode.ScreenSpace : Quality.ReflectionMode), value => Quality.ReflectionMode = (QualityReflectionMode)value),
            Range("SSR intensity", 0f, 2f, 0.05f, () => Quality.ScreenSpaceReflectionIntensity, value => Quality.ScreenSpaceReflectionIntensity = value),
            Range("SSR distance", 1f, 500f, 5f, () => Quality.ScreenSpaceReflectionMaxDistance, value => Quality.ScreenSpaceReflectionMaxDistance = value, "0' m'"),
            Range("SSR thickness", 0.01f, 2f, 0.01f, () => Quality.ScreenSpaceReflectionThickness, value => Quality.ScreenSpaceReflectionThickness = value, "0.00"),
            Range("SSR steps", 8f, 128f, 1f, () => Quality.ScreenSpaceReflectionSteps, value => Quality.ScreenSpaceReflectionSteps = (int)value, "0"),
            Range("SSR roughness", 0.045f, 1f, 0.01f, () => Quality.ScreenSpaceReflectionRoughnessLimit, value => Quality.ScreenSpaceReflectionRoughnessLimit = value, "0.00"),
            Range("Reflection strength", 0f, 1f, 0.01f, () => Quality.RayTracingReflectionStrength,
                value => Quality.RayTracingReflectionStrength = value),
            Choice("Reflection quality", PresetNames, () => (int)Quality.RayTracingReflectionQuality,
                value => Quality.RayTracingReflectionQuality = (QualityPreset)value),
        ],
        [
            Choice("Ambient occlusion", AmbientOcclusionModes, () => (int)(!RayTracingActive && Quality.AmbientOcclusionMode == QualityAmbientOcclusionMode.RayTraced
                ? QualityAmbientOcclusionMode.ScreenSpace : Quality.AmbientOcclusionMode), value => Quality.AmbientOcclusionMode = (QualityAmbientOcclusionMode)value),
            Range("SSAO intensity", 0f, 2f, 0.05f, () => Quality.ScreenSpaceAoIntensity, value => Quality.ScreenSpaceAoIntensity = value),
            Range("SSAO radius", 0.05f, 5f, 0.05f, () => Quality.ScreenSpaceAoRadius, value => Quality.ScreenSpaceAoRadius = value, "0.00"),
            Range("SSAO samples", 4f, 64f, 1f, () => Quality.ScreenSpaceAoSamples, value => Quality.ScreenSpaceAoSamples = (int)value, "0"),
            Range("RTAO intensity", 0f, 2f, 0.05f, () => Quality.RayTracedAoIntensity, value => Quality.RayTracedAoIntensity = value),
            Range("RTAO radius", 0.05f, 10f, 0.05f, () => Quality.RayTracedAoRadius, value => Quality.RayTracedAoRadius = value, "0.00"),
            Range("RTAO samples", 1f, 8f, 1f, () => Quality.RayTracedAoSamples, value => Quality.RayTracedAoSamples = (int)value, "0"),
        ],
        [
            Choice("Global illumination", GiModes, () => (int)(!RayTracingActive && Quality.GiMode == QualityGiMode.RayTraced
                ? QualityGiMode.ScreenSpace : Quality.GiMode), value => Quality.GiMode = (QualityGiMode)value),
            Range("SSGI intensity", 0f, 2f, 0.05f, () => Quality.ScreenSpaceGIIntensity, value => Quality.ScreenSpaceGIIntensity = value),
            Range("SSGI radius", 0.5f, 5f, 0.1f, () => Quality.ScreenSpaceGIRadius, value => Quality.ScreenSpaceGIRadius = value, "0.0' m'"),
        ],
        [
            new Setting("Antialiasing", ControlKind.Choice, () => Array.IndexOf(_antialiasingOptions, Quality.Antialiasing),
                value => Quality.Antialiasing = _antialiasingOptions[Math.Clamp((int)value, 0, _antialiasingOptions.Length - 1)],
                value => AntialiasingName(_antialiasingOptions[Math.Clamp((int)value, 0, _antialiasingOptions.Length - 1)]),
                0f, Math.Max(0, _antialiasingOptions.Length - 1)),
            Choice("SMAA quality", PresetNames, () => (int)Quality.SmaaQuality, value => Quality.SmaaQuality = (QualitySmaaQuality)value),
        ],
        [
            Toggle("Clouds", () => Scene.CloudsEnabled, value => Scene.CloudsEnabled = value),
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
