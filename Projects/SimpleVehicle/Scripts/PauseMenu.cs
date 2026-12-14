using Engine.Platform;
using Engine.Rendering;
using Engine.Scene;
using Engine.Scripting;

public sealed class PauseMenu : ScriptBehaviour
{
    [InspectorAssetDrop("InputActions")]
    public AssetReference InputActions;
    public string GameScene = "Scenes/SimpleVehicle.scene";

    private UIDocument? _document;
    private SettingsMenu? _settings;
    private PostProcessStep? _blur;
    private CursorMode _cursorMode;
    private bool _cursorSuppressed;
    private bool _open;
    private bool _pointerDown;
    private bool _shown;
    private float _progress;
    private int _selected;
    private float _pointerX = float.NaN;
    private float _pointerY = float.NaN;

    private InputActionAsset Actions => VehicleInput.Get(Scene, InputActions).Actions;

    public override void OnStart()
    {
        _document = Owner.GetComponent<UIDocument>() ?? Find("HUD")?.GetComponent<UIDocument>();
        _settings = Owner.GetComponent<SettingsMenu>();
    }

    public override void OnUpdate()
    {
        SteamInvite.Process(Scene, GameScene);
        if (_document is not { } document)
            return;
        _settings ??= Owner.GetComponent<SettingsMenu>();
        if (_settings?.IsOpen == true)
            return;
        bool settled = _progress is 0f or 1f;
        bool togglePressed = false;
        if (!_shown)
        {
            if (!settled)
                return;
            togglePressed = Actions.IsPressed("Menu.Toggle");
            if (!togglePressed)
                return;
        }
        if (!document.HasElement("PauseLayer"))
            return;
        if (_shown && settled)
            togglePressed = Actions.IsPressed("Menu.Toggle");
        if (settled && togglePressed)
            SetOpen(!_open);
        Animate(document);
        if (!_open || _progress < 1f)
            return;
        int direction = Actions.IsPressed("Menu.Up") ? -1 : Actions.IsPressed("Menu.Down") ? 1 : 0;
        if (direction != 0)
            Select((_selected + direction + 4) % 4);
        if (Actions.IsPressed("Menu.Confirm"))
        {
            Activate();
            return;
        }
        if (document.GetActualWidth("HudRoot") is float width && document.GetActualHeight("HudRoot") is float height && document.HasPointer)
        {
            float x = document.PointerX;
            float y = document.PointerY - (height - 256f) * 0.5f;
            if (x >= 0f && x < MathF.Min(width, 380f) && y >= 0f && y < 256f)
            {
                bool pressed = Actions.IsDown("Menu.Pointer") && !_pointerDown;
                if (pressed || x != _pointerX || document.PointerY != _pointerY)
                    Select((int)(y / 64f));
                if (pressed)
                    Activate();
            }
        }
        _pointerDown = Actions.IsDown("Menu.Pointer");
        _pointerX = document.PointerX;
        _pointerY = document.PointerY;
    }

    public override void OnDisable()
    {
        if (_shown)
            Restore();
        _open = _shown = false;
        _progress = 0f;
        if (_document is { } document)
        {
            document.SetVisible("PauseLayer", false);
            document.SetOpacity("PauseLayer", 0f);
            document.SetOpacity("GameplayLayer", 1f);
            document.SetOpacity("RadioContainer", 1f);
        }
        if (_blur is not null)
            _blur.Enabled = false;
    }

    private void SetOpen(bool open)
    {
        if (_document is not { } document)
            return;
        _open = open;
        if (open && !_shown)
        {
            _shown = true;
            _cursorMode = Input.CursorMode;
            _cursorSuppressed = Input.CursorCaptureSuppressed;
            Input.CursorCaptureSuppressed = true;
            Input.SetCursorLocked(false);
            _pointerDown = Actions.IsDown("Menu.Pointer");
            EnsureBlur();
            Select(0);
            document.SetText("SteamInviteStatus", "");
            document.SetVisible("PauseLayer", true);
        }
        document.RequestSmoothFrames(0.35f);
    }

    private void Animate(UIDocument document)
    {
        if (!_shown)
            return;
        float step = MathF.Max(Time.UnscaledDeltaTime, 0f) / 0.24f;
        _progress = Math.Clamp(_progress + (_open ? step : -step), 0f, 1f);
        float eased = _progress * _progress * (3f - 2f * _progress);
        document.SetOpacity("PauseLayer", eased);
        document.SetOpacity("GameplayLayer", 1f - eased);
        document.SetOpacity("RadioContainer", 1f - eased);
        if (_blur is not null)
        {
            _blur.Enabled = eased > 0.001f;
            _blur.Values.Set("Intensity", new[] { eased });
        }
        if (!_open && _progress == 0f)
        {
            document.SetVisible("PauseLayer", false);
            _shown = false;
            Restore();
        }
    }

    private void Restore()
    {
        Input.CursorMode = _cursorMode;
        Input.CursorCaptureSuppressed = _cursorSuppressed;
    }

    private void Select(int selected)
    {
        _selected = selected;
        for (int i = 0; i < 4; i++)
            _document?.SetOpacity($"PauseSelection{i}", i == selected ? 1f : 0f);
    }

    private void Activate()
    {
        if (_selected == 0)
        {
            Scene.EnumerateHierarchy().SelectMany(o => o.Components.OfType<NetworkManager>()).FirstOrDefault()?.LoadOfflineScene();
        }
        else if (_selected == 1)
        {
            _settings?.Open();
        }
        else if (_selected == 2)
        {
            NetworkManager? network = Scene.EnumerateHierarchy().SelectMany(o => o.Components.OfType<NetworkManager>()).FirstOrDefault();
            SteamTransport? steam = network?.IsHost == true ? network.Transport.Resolve<SteamTransport>(Scene) : null;
            bool opened = steam?.OpenInviteOverlay() == true;
            _document?.SetText("SteamInviteStatus", opened ? "" : steam is null ? "Start a Steam session to invite friends" : "Steam Overlay is unavailable");
        }
        else
        {
            Application.Quit();
        }
    }

    private void EnsureBlur()
    {
        if (_blur is not null)
            return;
        PostProcessStack? stack = Scene.EnumerateHierarchy().Select(o => o.GetComponent<PostProcessStack>()).FirstOrDefault(s => s is not null);
        if (stack is null)
            return;
        _blur = new PostProcessStep { Shader = "Shaders/Blur.slang", Stage = PostProcessStage.AfterPostProcess, Order = 901, Enabled = false };
        _blur.Values.Set("Intensity", new[] { 1f });
        _blur.Values.Set("Radius", new[] { 9f });
        _blur.Values.Set("Darken", new[] { 0.4f });
        stack.Steps.Add(_blur);
    }
}
