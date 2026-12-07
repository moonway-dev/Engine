using System;
using System.Collections.Generic;
using Engine.Audio;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Engine.Scripting;

public sealed class RadioTrack
{
    public string Title { get; set; } = string.Empty;

    public string Artist { get; set; } = string.Empty;

    [InspectorAssetDrop("Audio")]
    [InspectorTooltip("Audio file path relative to the project folder.")]
    public string Clip { get; set; } = string.Empty;
}

public sealed class RadioStation
{
    public string Name { get; set; } = string.Empty;

    [InspectorAssetDrop("Texture")]
    [InspectorTooltip("Station cover art shown in the selector row.")]
    public string Logo { get; set; } = string.Empty;

    [InspectorRange(0f, 1f)]
    [InspectorTooltip("Cover hue used while the station has no cover art.")]
    public float Tint { get; set; } = 0.58f;

    public List<RadioTrack> Tracks { get; set; } = [];
}

public sealed class RadioController : ScriptBehaviour
{
    [InspectorAssetDrop("InputActions")]
    public AssetReference InputActions;

    private const string Layer = "RadioLayer";
    private const string Backdrop = "RadioBackdrop";
    private const string Viewbox = "RadioViewbox";
    private const string LogoRow = "LogoRow";
    private const string Frame = "RadioFrame";
    private const string ArrowLeft = "ArrowLeft";
    private const string ArrowRight = "ArrowRight";
    private const string GameplayHud = "GameplayHud";
    private const string BlurShader = "Shaders/Blur.slang";
    private const float PanelWidth = 760f;
    private const float RowCenter = PanelWidth * 0.5f;
    private const float RowHeight = 80f;
    private const float ActiveSpacing = 68f;
    private const float InactiveSpacing = 54f;
    private const float ActiveSize = 62f;
    private const float IdleSize = 46f;
    private const float ArrowTop = 96f;
    private const float SingleLineShift = 9.5f;
    private const float SwipeOffset = 64f;
    private const float GainFadeSeconds = 0.22f;
    private const int SlotCount = 8;

    static RadioController()
    {
        SceneSerializer.RegisterSupportedType(typeof(RadioStation));
        SceneSerializer.RegisterSupportedType(typeof(RadioTrack));
    }

    public List<RadioStation> Stations = [];

    [InspectorTooltip("Entity hosting the UI document. Empty falls back to this object or to an object named HUD.")]
    public EntityReference Ui;

    [InspectorTooltip("Camera hosting the post-process stack used for the backdrop blur.")]
    public EntityReference Camera;

    [InspectorRange(0f, 1f)]
    public float Volume = 0.8f;

    [InspectorRange(0.05f, 1f)]
    public float OpenDuration = 0.26f;

    [InspectorRange(0.05f, 1.5f)]
    public float SwipeDuration = 0.45f;

    [InspectorRange(1f, 30f)]
    public float SwitchSpeed = 9f;

    [InspectorRange(0f, 40f)]
    public float BlurRadius = 9f;

    [InspectorRange(0f, 1f)]
    public float BlurStrength = 1f;

    [InspectorTooltip("Keep every station playing in the background. Off pauses inactive stations and resumes them where they stopped.")]
    public bool BackgroundStations = true;

    public bool StartPowered = true;

    private sealed class SwipeRow
    {
        public string ElementA = string.Empty;
        public string ElementB = string.Empty;
        public string Text = string.Empty;
        public float Top;
        public bool BActive;
        public float Progress = 1f;
        public float Direction = 1f;
    }

    private readonly List<AudioSource> _sources = [];
    private readonly List<float> _gains = [];
    private readonly List<float> _silent = [];
    private readonly List<int> _trackIndex = [];
    private readonly List<int> _orderPos = [];
    private readonly List<List<int>> _orders = [];
    private readonly List<List<int>> _nextOrders = [];
    private readonly SwipeRow[] _rows =
    [
        new SwipeRow { ElementA = "TitleA", ElementB = "TitleB", Top = 90f },
        new SwipeRow { ElementA = "ArtistA", ElementB = "ArtistB", Top = 109f },
    ];
    private readonly string[] _initials = new string[SlotCount];
    private UIDocument? _document;
    private PostProcessStep? _blurStep;
    private bool _powered = true;
    private bool _open;
    private bool _shown;
    private bool _built;
    private float _openProgress;
    private float _scroll;
    private float _rowPosition;
    private float _lineShift;
    private int _active;

    [InspectorHidden]
    public static bool CapturesInput { get; private set; }

    private InputActionAsset Actions => VehicleInput.Get(Scene, InputActions).Actions;

    public override void OnStart()
    {
        _document = Ui.Resolve(Scene)?.GetComponent<UIDocument>()
            ?? Owner.GetComponent<UIDocument>()
            ?? Find("HUD")?.GetComponent<UIDocument>();
        _powered = StartPowered;
        BuildSources();
        BuildSlots();
        EnsureBlur();
        ApplyStation(_active, 1f, false);
        if (_sources.Count > 0)
        {
            _rowPosition = _active;
            _gains[_active] = _powered ? 1f : 0f;
        }
    }

    public override void OnUpdate()
    {
        if (_document is not { } document)
            return;
        if (!_built && Stations.Count > 0)
        {
            BuildSources();
            BuildSlots();
            EnsureBlur();
            ApplyStation(_active, 1f, false);
        }
        if (!Input.CursorCaptureSuppressed && Actions.IsPressed("Radio.Power") && _sources.Count > 0)
        {
            _powered = !_powered;
            document.RequestSmoothFrames(0.5f);
            ApplyStation(_active, 1f, true);
        }
        bool open = !Input.CursorCaptureSuppressed && Stations.Count > 0 && Actions.IsDown("Radio.Select");
        CapturesInput = open;
        if (open != _open)
        {
            _open = open;
            if (open && !_shown)
            {
                _shown = true;
                BuildSlots();
                document.SetOpacity(Layer, 0f);
                document.SetVisible(Layer, true);
            }
            document.RequestSmoothFrames(OpenDuration + 0.2f);
        }
        Animate(document);
        if (_open && _openProgress > 0.3f)
            ReadInput(document);
        UpdateAudio();
        UpdateBlur();
    }

    public override void OnDisable()
    {
        CapturesInput = false;
        _open = false;
        _shown = false;
        _openProgress = 0f;
        if (_blurStep is not null)
            _blurStep.Enabled = false;
        if (_document is { } document)
        {
            document.SetOpacity(Layer, 0f);
            document.SetVisible(Layer, false);
            document.SetOpacity(GameplayHud, 1f);
            document.SetVisible(GameplayHud, true);
        }
    }

    private void BuildSources()
    {
        if (_sources.Count > 0 || Stations.Count == 0)
            return;
        Guid mixerId = Audio.FindMixer("Music")?.Id ?? Guid.Empty;
        for (int index = 0; index < Stations.Count; index++)
        {
            GameObject host = CreateChild($"Radio_{index}");
            AudioSource source = host.AddComponent<AudioSource>();
            source.MixerId = mixerId;
            source.BlendMode = AudioBlendMode.TwoD;
            source.SpatialBlend = 0f;
            source.Loop = false;
            source.PlayOnAwake = false;
            source.Volume = 0f;
            _sources.Add(source);
            _gains.Add(0f);
            _silent.Add(0f);
            _trackIndex.Add(0);
            _orderPos.Add(0);
            _orders.Add([]);
            _nextOrders.Add([]);
            FillOrder(_orders[index], Stations[index].Tracks.Count, -1);
            PlayCurrent(index);
        }
        _built = true;
    }

    private static void FillOrder(List<int> order, int count, int avoid)
    {
        order.Clear();
        for (int index = 0; index < count; index++)
            order.Add(index);
        for (int index = order.Count - 1; index > 0; index--)
        {
            int swap = Random.Shared.Next(index + 1);
            (order[index], order[swap]) = (order[swap], order[index]);
        }
        if (order.Count > 1 && order[0] == avoid)
        {
            int swap = 1 + Random.Shared.Next(order.Count - 1);
            (order[0], order[swap]) = (order[swap], order[0]);
        }
    }

    private int SuccessorIndex(int station)
    {
        List<RadioTrack> tracks = Stations[station].Tracks;
        if (tracks.Count == 0)
            return -1;
        List<int> order = _orders[station];
        int position = _orderPos[station] + 1;
        if (position < order.Count)
            return order[position] % tracks.Count;
        List<int> next = _nextOrders[station];
        if (next.Count == 0)
            FillOrder(next, tracks.Count, _trackIndex[station]);
        return next[0] % tracks.Count;
    }

    private void PreloadSuccessor(int station)
    {
        int index = SuccessorIndex(station);
        if (index < 0 || index >= Stations[station].Tracks.Count)
            return;
        Engine.Scripting.Audio.Preload(Stations[station].Tracks[index].Clip);
    }

    private void PlayCurrent(int station)
    {
        AudioSource source = _sources[station];
        List<RadioTrack> tracks = Stations[station].Tracks;
        if (tracks.Count == 0)
            return;
        List<int> order = _orders[station];
        if (order.Count == 0)
            return;
        int position = _orderPos[station] % order.Count;
        _orderPos[station] = position;
        int track = order[position] % tracks.Count;
        _trackIndex[station] = track;
        source.Clip = tracks[track].Clip;
        _silent[station] = 0f;
        if (!string.IsNullOrWhiteSpace(tracks[track].Clip))
            source.Play();
        PreloadSuccessor(station);
    }

    private void AdvanceTrack(int station, bool report)
    {
        List<RadioTrack> tracks = Stations[station].Tracks;
        if (tracks.Count == 0)
            return;
        List<int> order = _orders[station];
        int position = _orderPos[station] + 1;
        if (position >= order.Count)
        {
            List<int> next = _nextOrders[station];
            if (next.Count == 0)
                FillOrder(next, tracks.Count, _trackIndex[station]);
            _orders[station] = next;
            order.Clear();
            _nextOrders[station] = order;
            position = 0;
        }
        _orderPos[station] = position;
        PlayCurrent(station);
        if (report && station == _active)
            ApplyStation(station, 1f, true);
    }

    private void UpdateAudio()
    {
        float deltaTime = MathF.Max(Time.UnscaledDeltaTime, 0f);
        for (int index = 0; index < _sources.Count; index++)
        {
            AudioSource source = _sources[index];
            bool audible = index == _active;
            float target = _powered && audible ? 1f : 0f;
            float step = GainFadeSeconds > 0f ? deltaTime / GainFadeSeconds : 1f;
            float gain = _gains[index];
            _gains[index] = MathF.Abs(target - gain) <= step ? target : gain + MathF.Sign(target - gain) * step;
            source.Volume = _gains[index] * Volume;
            if (!BackgroundStations && !audible)
            {
                if (!source.IsPaused)
                    source.Pause();
                continue;
            }
            if (source.IsPaused)
                source.Resume();
            if (string.IsNullOrWhiteSpace(source.Clip))
                continue;
            if (source.IsPlaying || source.IsLoading)
            {
                _silent[index] = 0f;
                continue;
            }
            _silent[index] += deltaTime;
            if (_silent[index] >= 0.4f)
                AdvanceTrack(index, true);
        }
    }

    private void ReadInput(UIDocument document)
    {
        float scroll = Actions.ReadValue("Radio.Scroll");
        if (Stations.Count > 1 && MathF.Abs(scroll) > 0.0001f)
        {
            _scroll += scroll;
            if (MathF.Abs(_scroll) >= 0.5f)
            {
                int direction = _scroll > 0f ? -1 : 1;
                _scroll = 0f;
                SelectStation(_active + direction, direction);
            }
        }
        else if (MathF.Abs(scroll) <= 0.0001f)
        {
            _scroll = 0f;
        }
        if (Actions.IsPressed("Radio.Previous"))
            SelectStation(_active - 1, -1);
        else if (Actions.IsPressed("Radio.Next"))
            SelectStation(_active + 1, 1);
    }

    private void SelectStation(int index, int direction)
    {
        if (Stations.Count == 0)
            return;
        int wrapped = ((index % Stations.Count) + Stations.Count) % Stations.Count;
        if (wrapped == _active)
            return;
        _active = wrapped;
        ApplyStation(_active, direction, true);
        _document?.RequestSmoothFrames(0.4f);
    }

    private void ApplyStation(int station, float direction, bool swipe)
    {
        if (Stations.Count == 0)
            return;
        List<RadioTrack> tracks = Stations[station].Tracks;
        RadioTrack? track = tracks.Count > 0 ? tracks[_trackIndex.Count > station ? _trackIndex[station] % tracks.Count : 0] : null;
        if (!_powered)
        {
            SetRow(0, "OFF", swipe, direction);
            SetRow(1, string.Empty, swipe, direction);
            return;
        }
        SetRow(0, track?.Title ?? string.Empty, swipe, direction);
        SetRow(1, track?.Artist ?? string.Empty, swipe, direction);
    }

    private void SetRow(int row, string text, bool swipe, float direction)
    {
        SwipeRow target = _rows[row];
        if (target.Text == text)
            return;
        target.Text = text;
        target.Progress = swipe ? 0f : 1f;
        target.Direction = direction >= 0f ? 1f : -1f;
        target.BActive = swipe && !target.BActive;
        if (_document is { } document)
            document.SetText(target.BActive ? target.ElementB : target.ElementA, text);
    }

    private void BuildSlots()
    {
        if (_document is not { } document || Stations.Count == 0)
            return;
        for (int index = 0; index < Stations.Count; index++)
        {
            string tile = $"RadioTile{index}";
            if (!document.HasElement(tile))
            {
                document.AddRect(LogoRow, tile);
                document.AddImage(LogoRow, $"RadioLogo{index}");
            }
            Vector3 color = Hue(Stations[index].Tint);
            document.SetFill(tile, color.X, color.Y, color.Z, 0.85f);
            document.SetImageSource($"RadioLogo{index}", Stations[index].Logo);
            document.SetVisible(tile, !HasLogo(index));
        }
        document.RemoveElement(Frame);
        document.AddRect(LogoRow, Frame);
        for (int index = 0; index < SlotCount; index++)
        {
            bool used = index < Stations.Count;
            document.SetVisible($"RadioInitials{index}", used);
            if (!used)
                continue;
            string initials = Initials(Stations[index].Name);
            if (_initials[index] != initials)
            {
                _initials[index] = initials;
                document.SetText($"RadioInitials{index}", initials);
            }
        }
        for (int index = 0; index < _rows.Length; index++)
        {
            SwipeRow row = _rows[index];
            row.Progress = 1f;
            row.BActive = false;
            document.SetVisible(row.ElementB, false);
            document.SetVisible(row.ElementA, true);
            document.SetText(row.ElementA, row.Text);
            document.SetOpacity(row.ElementA, 1f);
            document.SetOpacity(row.ElementB, 0f);
            float top = RowTop(index);
            document.SetPosition(row.ElementA, CenterX(document, row.ElementA), top);
            document.SetPosition(row.ElementB, CenterX(document, row.ElementB), top);
        }
        LayoutArrows(document);
    }

    private void Animate(UIDocument document)
    {
        float deltaTime = MathF.Max(Time.UnscaledDeltaTime, 0f);
        float target = _open ? 1f : 0f;
        float step = OpenDuration > 0.01f ? deltaTime / OpenDuration : 1f;
        float remaining = target - _openProgress;
        if (MathF.Abs(remaining) > 0.0001f)
        {
            _openProgress = MathF.Abs(remaining) <= step ? target : _openProgress + MathF.Sign(remaining) * step;
            document.RequestSmoothFrames(0.1f);
        }
        if (!_shown)
            return;
        if (_openProgress <= 0.0001f && !_open)
        {
            _shown = false;
            document.SetOpacity(Layer, 0f);
            document.SetVisible(Layer, false);
            document.SetOpacity(GameplayHud, 1f);
            document.SetVisible(GameplayHud, true);
            return;
        }
        float eased = Ease(_openProgress);
        document.SetOpacity(GameplayHud, 1f - eased);
        document.SetVisible(GameplayHud, eased < 0.999f);
        document.SetOpacity(Layer, eased);
        document.SetOpacity(Backdrop, 0.92f);
        document.SetMargin(Viewbox, 0f, MathUtil.Lerp(-30f, 42f, eased), 0f, 0f);
        document.SetOpacity(Viewbox, 1f);
        float speed = MathF.Max(SwitchSpeed, 0.5f);
        float travel = _active - _rowPosition;
        if (MathF.Abs(travel) > 0.0008f)
        {
            float move = MathF.Min(MathF.Abs(travel), (MathF.Abs(travel) * 2.6f + 0.5f) * deltaTime * speed * 0.4f);
            _rowPosition += MathF.Sign(travel) * move;
            document.RequestSmoothFrames(0.1f);
        }
        else
        {
            _rowPosition = _active;
        }
        LayoutLogos(document);
        AnimateRows(document, deltaTime);
        LayoutArrows(document);
    }

    private void LayoutLogos(UIDocument document)
    {
        float pulse = _openProgress;
        float activeDistance = MathF.Abs(_rowPosition - _active);
        for (int index = 0; index < Stations.Count; index++)
        {
            float delta = index - _rowPosition;
            float distance = MathF.Abs(delta);
            float closeness = MathUtil.Clamp(1f - distance, 0f, 1f);
            float size = MathUtil.Lerp(IdleSize, ActiveSize, closeness * closeness);
            float offset = MathF.Min(distance, 1f) * ActiveSpacing + MathF.Max(0f, distance - 1f) * InactiveSpacing;
            float x = RowCenter + MathF.CopySign(offset, delta) - size * 0.5f;
            float y = (RowHeight - size) * 0.5f + (1f - closeness) * 2f;
            float opacity = MathUtil.Clamp(1f - (distance - 2.6f) / 1.4f, 0f, 1f) * pulse;
            document.SetSize($"RadioTile{index}", size, size);
            document.SetPosition($"RadioTile{index}", x, y);
            document.SetOpacity($"RadioTile{index}", opacity);
            document.SetCornerRadius($"RadioTile{index}", size * 0.18f);
            document.SetSize($"RadioLogo{index}", size, size);
            document.SetPosition($"RadioLogo{index}", x, y);
            document.SetOpacity($"RadioLogo{index}", opacity);
            document.SetCornerRadius($"RadioLogo{index}", size * 0.18f);
            if (index >= SlotCount)
                continue;
            document.SetPosition($"RadioInitials{index}", x, y + size * 0.28f);
            document.SetWidth($"RadioInitials{index}", size);
            document.SetFontSize($"RadioInitials{index}", MathF.Round(size * 0.34f));
            document.SetOpacity($"RadioInitials{index}", HasLogo(index) ? 0f : opacity);
        }
        float activeSize = MathUtil.Lerp(IdleSize, ActiveSize, MathUtil.Clamp(1f - activeDistance, 0f, 1f));
        float frameSize = activeSize + 10f;
        document.SetVisible(Frame, pulse > 0.01f);
        document.SetSize(Frame, frameSize, frameSize);
        document.SetPosition(Frame, RowCenter - frameSize * 0.5f, (RowHeight - frameSize) * 0.5f);
        document.SetCornerRadius(Frame, frameSize * 0.22f);
        document.SetStroke(Frame, 1f, 1f, 1f, 0.92f * pulse * MathUtil.Clamp(1f - activeDistance * 0.4f, 0f, 1f), 2f);
        float arrows = 0.35f + MathUtil.Clamp(1f - activeDistance, 0f, 1f) * 0.45f;
        document.SetOpacity(ArrowLeft, pulse * arrows);
        document.SetOpacity(ArrowRight, pulse * arrows);
    }

    private bool HasLogo(int index) => index < Stations.Count && !string.IsNullOrWhiteSpace(Stations[index].Logo);

    private void AnimateRows(UIDocument document, float deltaTime)
    {
        float step = SwipeDuration > 0.01f ? deltaTime / SwipeDuration : 1f;
        _lineShift = MathUtil.Lerp(_lineShift, TargetLineShift(), MathUtil.Clamp(deltaTime * 14f, 0f, 1f));
        for (int index = 0; index < _rows.Length; index++)
        {
            SwipeRow row = _rows[index];
            string incoming = row.BActive ? row.ElementB : row.ElementA;
            string outgoing = row.BActive ? row.ElementA : row.ElementB;
            float incomingX = CenterX(document, incoming);
            float top = RowTop(index);
            if (row.Progress >= 1f)
            {
                document.SetPosition(incoming, incomingX, top);
                continue;
            }
            row.Progress = MathF.Min(1f, row.Progress + step);
            float eased = 1f - MathF.Pow(1f - row.Progress, 3f);
            float outgoingX = CenterX(document, outgoing);
            document.SetVisible(outgoing, row.Progress < 1f);
            document.SetVisible(incoming, true);
            document.SetPosition(outgoing, outgoingX - row.Direction * SwipeOffset * eased, top);
            document.SetPosition(incoming, incomingX + row.Direction * SwipeOffset * (1f - eased), top);
            document.SetOpacity(outgoing, 1f - eased);
            document.SetOpacity(incoming, eased);
            document.RequestSmoothFrames(0.1f);
            if (row.Progress >= 1f)
            {
                document.SetVisible(outgoing, false);
                document.SetOpacity(outgoing, 0f);
                document.SetPosition(outgoing, outgoingX, top);
            }
        }
    }

    private float RowTop(int row)
    {
        SwipeRow target = _rows[row];
        return target.Top + (row == 0 ? _lineShift : 0f) + (row == 1 ? -_lineShift : 0f);
    }

    private float TargetLineShift()
    {
        bool title = !string.IsNullOrEmpty(_rows[0].Text);
        bool artist = !string.IsNullOrEmpty(_rows[1].Text);
        if (title && !artist)
            return SingleLineShift;
        if (!title && artist)
            return -SingleLineShift;
        return 0f;
    }

    private static float CenterX(UIDocument document, string id)
    {
        float width = document.GetActualWidth(id) ?? 0f;
        return RowCenter - width * 0.5f;
    }

    private void LayoutArrows(UIDocument document)
    {
        float half = MathF.Max(MeasureRow(document, 0), MeasureRow(document, 1)) * 0.5f;
        half = Math.Clamp(half, 26f, PanelWidth * 0.5f - 46f);
        float gap = 16f;
        float arrowWidth = document.GetActualWidth(ArrowLeft) ?? 12f;
        document.SetPosition(ArrowLeft, RowCenter - half - gap - arrowWidth, ArrowTop);
        document.SetPosition(ArrowRight, RowCenter + half + gap, ArrowTop);
    }

    private float MeasureRow(UIDocument document, int row)
    {
        SwipeRow target = _rows[row];
        string id = target.BActive ? target.ElementB : target.ElementA;
        return document.GetActualWidth(id) ?? 0f;
    }

    private void EnsureBlur()
    {
        if (_blurStep is not null)
            return;
        PostProcessStack? stack = ResolveStack();
        if (stack is null)
            return;
        foreach (PostProcessStep step in stack.Steps)
        {
            if (IsBlurShader(step.Shader))
            {
                _blurStep = step;
                break;
            }
        }
        if (_blurStep is not null)
            return;
        _blurStep = new PostProcessStep
        {
            Shader = BlurShader,
            Stage = PostProcessStage.AfterPostProcess,
            Order = 900,
            Enabled = false,
        };
        stack.Steps.Add(_blurStep);
    }

    private static bool IsBlurShader(string shader)
    {
        string path = shader.Replace('\\', '/');
        int slash = path.LastIndexOf('/');
        string name = slash >= 0 ? path[(slash + 1)..] : path;
        return name.Equals("Blur.slang", StringComparison.OrdinalIgnoreCase);
    }

    private PostProcessStack? ResolveStack()
    {
        GameObject? reference = Camera.Resolve(Scene);
        if (reference is not null && FindStack(reference) is { } direct)
            return direct;
        foreach (string name in new[] { "ChaseCamera", "Main Camera", "Camera" })
        {
            GameObject? named = Find(name);
            if (named is not null && FindStack(named) is { } found)
                return found;
        }
        foreach (GameObject gameObject in Scene.EnumerateHierarchy())
        {
            if (FindStack(gameObject) is { } stack)
                return stack;
        }
        return null;
    }

    private static PostProcessStack? FindStack(GameObject gameObject)
    {
        if (gameObject.GetComponent<PostProcessStack>() is { } direct)
            return direct;
        foreach (GameObject child in gameObject.Children)
        {
            if (child.GetComponent<PostProcessStack>() is { } nested)
                return nested;
        }
        return null;
    }

    private void UpdateBlur()
    {
        if (_blurStep is null)
            return;
        float amount = BlurStrength * _openProgress;
        bool active = amount > 0.001f && BlurRadius > 0.01f;
        if (_blurStep.Enabled != active)
            _blurStep.Enabled = active;
        if (!active)
            return;
        _blurStep.Values.Set("Intensity", new[] { amount });
        _blurStep.Values.Set("Radius", new[] { BlurRadius });
        _blurStep.Values.Set("Darken", new[] { 0.4f * BlurStrength });
    }

    private static string Initials(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "?";
        string[] words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 1)
            return words[0].Length >= 2 ? words[0][..2].ToUpperInvariant() : words[0].ToUpperInvariant();
        int count = Math.Min(words.Length, 3);
        Span<char> letters = stackalloc char[count];
        for (int index = 0; index < count; index++)
            letters[index] = char.ToUpperInvariant(words[index][0]);
        return new string(letters);
    }

    private static Vector3 Hue(float hue)
    {
        float h = (hue - MathF.Floor(hue)) * 6f;
        float x = 1f - MathF.Abs(h % 2f - 1f);
        Vector3 rgb = h < 1f ? new Vector3(1f, x, 0f)
            : h < 2f ? new Vector3(x, 1f, 0f)
            : h < 3f ? new Vector3(0f, 1f, x)
            : h < 4f ? new Vector3(0f, x, 1f)
            : h < 5f ? new Vector3(x, 0f, 1f)
            : new Vector3(1f, 0f, x);
        return rgb * 0.62f + new Vector3(0.38f);
    }

    private static float Ease(float value)
    {
        float clamped = MathUtil.Clamp(value, 0f, 1f);
        return clamped * clamped * (3f - 2f * clamped);
    }
}
