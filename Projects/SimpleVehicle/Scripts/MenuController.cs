using Engine.Scene;
using Engine.Scripting;
using Engine.Platform;

public sealed class MenuController : ScriptBehaviour
{
    [InspectorAssetDrop("InputActions")]
    public AssetReference InputActions;
    public string GameScene = "Scenes/SimpleVehicle.scene";

    private static readonly string[] SelectionNames =
    {
        "HostServerSelection",
        "PlaySingleSelection",
        "ConnectSelection",
        "SettingsSelection",
        "ExitSelection"
    };

    private UIDocument? _document;
    private SettingsMenu? _settings;
    private int _selected;
    private int _previousSelected;
    private bool _selectionTransitionActive;
    private float _selectionTransition;
    private bool _pointerDown;
    private float _lastUpdateTime;
    private float _lastLayoutWidth = -1f;
    private float _lastLayoutHeight = -1f;
    private CursorMode _previousCursorMode;
    private bool _previousCursorCaptureSuppressed;
    private readonly TileBounds[] _tiles = new TileBounds[5];
    private int _navigationRow;
    private float _lastPointerX = float.NaN;
    private float _lastPointerY = float.NaN;

    private InputActionAsset Actions => VehicleInput.Get(Scene, InputActions).Actions;

    public override void OnStart()
    {
        _document = Owner.GetComponent<UIDocument>();
        _previousCursorMode = Input.CursorMode;
        _previousCursorCaptureSuppressed = Input.CursorCaptureSuppressed;
        _lastUpdateTime = Time.TotalTime;
        Input.SetCursorLocked(false);
        Input.CursorCaptureSuppressed = true;
    }

    public override void OnUpdate()
    {
        SteamInvite.Process(Scene, GameScene);
        if (_document is not { } document)
            return;

        _settings ??= Owner.Components.OfType<Script>()
            .Select(script => script.Instance)
            .OfType<SettingsMenu>()
            .FirstOrDefault();

        float now = Time.TotalTime;
        float deltaTime = Math.Clamp(now - _lastUpdateTime, 0f, 0.05f);
        _lastUpdateTime = now;

        if (document.GetActualWidth("HudRoot") is not float viewportWidth ||
            document.GetActualHeight("HudRoot") is not float viewportHeight ||
            viewportWidth <= 1f || viewportHeight <= 1f)
            return;

        if (MathF.Abs(viewportWidth - _lastLayoutWidth) > 0.5f ||
            MathF.Abs(viewportHeight - _lastLayoutHeight) > 0.5f)
        {
            CalculateTileLayout(viewportWidth, viewportHeight, _tiles);
            _lastLayoutWidth = viewportWidth;
            _lastLayoutHeight = viewportHeight;
        }

        if (_settings?.IsOpen == true)
        {
            _pointerDown = Actions.IsDown("Menu.Pointer");
            return;
        }

        int requestedSelection = _selected;
        if (Actions.IsPressed("Menu.Up"))
            requestedSelection = _selected switch { 1 => 0, 4 => 3, _ => _selected };
        else if (Actions.IsPressed("Menu.Down"))
            requestedSelection = _selected switch { 0 => 1, 3 => 4, _ => _selected };
        else if (Actions.IsPressed("Menu.Left"))
            requestedSelection = _selected switch { 2 => _navigationRow, 3 or 4 => 2, _ => _selected };
        else if (Actions.IsPressed("Menu.Right"))
            requestedSelection = _selected switch { 0 or 1 => 2, 2 => 3 + _navigationRow, _ => _selected };

        if (requestedSelection != _selected)
            ChangeSelection(requestedSelection);

        if (document.HasPointer && (document.PointerX != _lastPointerX || document.PointerY != _lastPointerY))
        {
            _lastPointerX = document.PointerX;
            _lastPointerY = document.PointerY;
            int hovered = HitTest(document.PointerX, document.PointerY);
            if (hovered >= 0)
                ChangeSelection(hovered);
        }

        UpdateSelectionFade(document, deltaTime);

        if (Actions.IsPressed("Menu.Confirm"))
            Activate();

        bool down = Actions.IsDown("Menu.Pointer");
        if (down && !_pointerDown && document.HasPointer)
        {
            int slot = HitTest(document.PointerX, document.PointerY);
            if (slot >= 0)
            {
                ChangeSelection(slot);
                TileBounds tile = _tiles[slot];
                bool addressField = slot == 2 &&
                    document.PointerX >= tile.X + tile.Width * 0.07f &&
                    document.PointerX <= tile.X + tile.Width * 0.93f &&
                    document.PointerY >= tile.Y + tile.Height * 0.76f &&
                    document.PointerY <= tile.Y + tile.Height * 0.95f;

                if (!addressField)
                    Activate();
            }
        }

        _pointerDown = down;
    }

    public override void OnDisable()
    {
        Input.CursorMode = _previousCursorMode;
        Input.CursorCaptureSuppressed = _previousCursorCaptureSuppressed;
    }

    private void ChangeSelection(int next)
    {
        if (next == _selected)
            return;

        _previousSelected = _selected;
        _selected = next;
        if (next == 0 || next == 3)
            _navigationRow = 0;
        else if (next == 1 || next == 4)
            _navigationRow = 1;
        _selectionTransition = 0f;
        _selectionTransitionActive = true;
    }

    private void UpdateSelectionFade(UIDocument document, float deltaTime)
    {
        if (!_selectionTransitionActive)
            return;

        _selectionTransition = MathF.Min(1f, _selectionTransition + deltaTime / 0.14f);
        float newOpacity = _selectionTransition;
        float oldOpacity = 1f - newOpacity;
        for (int i = 0; i < SelectionNames.Length; i++)
            if (i != _previousSelected && i != _selected)
                document.SetOpacity(SelectionNames[i], 0f);
        document.SetOpacity(SelectionNames[_previousSelected], oldOpacity);
        document.SetOpacity(SelectionNames[_selected], newOpacity);

        if (_selectionTransition >= 1f)
        {
            document.SetOpacity(SelectionNames[_previousSelected], 0f);
            document.SetOpacity(SelectionNames[_selected], 1f);
            _selectionTransitionActive = false;
        }
    }

    private static void CalculateTileLayout(float width, float height, TileBounds[] tiles)
    {
        const float outerMargin = 36f;
        const float tileMargin = 10f;
        float contentWidth = MathF.Max(1f, width - outerMargin * 2f);
        float contentHeight = MathF.Max(1f, height - outerMargin * 2f);
        float leftColumnWidth = contentWidth / 3.3f;
        float centerColumnWidth = leftColumnWidth * 1.15f;
        float rightColumnWidth = centerColumnWidth;
        float halfHeight = contentHeight * 0.5f;
        float tileWidthLeft = MathF.Max(1f, leftColumnWidth - tileMargin * 2f);
        float tileHeightLeft = MathF.Max(1f, halfHeight - tileMargin * 2f);
        float tileHeightFull = MathF.Max(1f, contentHeight - tileMargin * 2f);

        tiles[0] = new TileBounds(
            outerMargin + tileMargin,
            outerMargin + tileMargin,
            tileWidthLeft,
            tileHeightLeft);
        tiles[1] = new TileBounds(
            outerMargin + tileMargin,
            outerMargin + halfHeight + tileMargin,
            tileWidthLeft,
            tileHeightLeft);
        tiles[2] = new TileBounds(
            outerMargin + leftColumnWidth + tileMargin,
            outerMargin + tileMargin,
            MathF.Max(1f, centerColumnWidth - tileMargin * 2f),
            tileHeightFull);
        tiles[3] = new TileBounds(
            outerMargin + leftColumnWidth + centerColumnWidth + tileMargin,
            outerMargin + tileMargin,
            MathF.Max(1f, rightColumnWidth - tileMargin * 2f),
            tileHeightLeft);
        tiles[4] = new TileBounds(
            outerMargin + leftColumnWidth + centerColumnWidth + tileMargin,
            outerMargin + halfHeight + tileMargin,
            MathF.Max(1f, rightColumnWidth - tileMargin * 2f),
            tileHeightLeft);
    }

    private int HitTest(float x, float y)
    {
        for (int i = 0; i < _tiles.Length; i++)
        {
            TileBounds tile = _tiles[i];
            if (x >= tile.X && x <= tile.X + tile.Width &&
                y >= tile.Y && y <= tile.Y + tile.Height)
                return i;
        }

        return -1;
    }

    private void Activate()
    {
        if (_selected == 4)
        {
            Application.Quit();
            return;
        }

        if (_selected == 3)
        {
            _settings?.Open();
            return;
        }

        NetworkManager? network = Scene.EnumerateHierarchy()
            .SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>())
            .FirstOrDefault();

        if (network is null)
            return;

        network.PlayerPrefabVariants = [new AssetReference("Prefabs/Audi_RS6.prefab"), new AssetReference("Prefabs/Chevrolet_Camaro.prefab"), new AssetReference("Prefabs/Lamborghini_Urus.prefab")];
        network.SelectedPlayerPrefab = Array.IndexOf(new[] { "Mercedes", "Audi RS6", "Chevrolet Camaro", "Lamborghini Urus" }, Preferences.GetString("Vehicle", "Mercedes"));
        if (network.SelectedPlayerPrefab < 0) network.SelectedPlayerPrefab = 0;

        if (_selected == 0 || _selected == 1)
        {
            network.StartHostAndLoadScene(GameScene);
            return;
        }

        string address = _document?.GetText("ServerAddress")?.Trim() ?? string.Empty;
        if (address.Length == 0)
            return;

        network.Address = address;
        network.StartClientAndLoadScene(GameScene);
    }

    private readonly struct TileBounds
    {
        public TileBounds(float x, float y, float width, float height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public float X { get; }
        public float Y { get; }
        public float Width { get; }
        public float Height { get; }
    }
}

internal static class SteamInvite
{
    private static string _address = string.Empty;
    private static int _port;

    public static void Process(Engine.Scene.Scene scene, string gameScene)
    {
        NetworkManager? network = scene.EnumerateHierarchy().SelectMany(o => o.Components.OfType<NetworkManager>()).FirstOrDefault();
        SteamTransport? steam = network?.Owner.GetComponent<SteamTransport>();
        if (network is null || steam is null) return;
        if (steam.TryTakeInvite(out string address, out int port)) { _address = address; _port = port; }
        if (_address.Length == 0) return;
        network.Transport = steam.Id;
        steam.VirtualPort = _port;
        network.Address = _address;
        network.PlayerPrefabVariants = [new AssetReference("Prefabs/Audi_RS6.prefab"), new AssetReference("Prefabs/Chevrolet_Camaro.prefab"), new AssetReference("Prefabs/Lamborghini_Urus.prefab")];
        network.SelectedPlayerPrefab = Math.Max(0, Array.IndexOf(new[] { "Mercedes", "Audi RS6", "Chevrolet Camaro", "Lamborghini Urus" }, Preferences.GetString("Vehicle", "Mercedes")));
        if (network.StartClientAndLoadScene(gameScene)) _address = string.Empty;
    }
}
