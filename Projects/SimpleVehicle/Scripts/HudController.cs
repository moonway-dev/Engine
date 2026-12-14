using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Engine.Scripting;
using SceneFootprint = Engine.Rendering.SceneFootprint;
using SceneQuery = Engine.Rendering.SceneQuery;

public enum MinimapExpandCurve
{
    Linear,
    Smooth,
    EaseInOut,
    EaseOutBack,
}

public sealed class HudController : ScriptBehaviour
{
    [InspectorAssetDrop("InputActions")]
    public AssetReference InputActions;

    public EntityReference Camera;
    public EntityReference Ui;

    [InspectorTooltip("World meters mapped to one minimap pixel.")]
    [InspectorRange(0.2f, 8f)]
    public float MapPixelsPerMeter = 2.4f;

    [InspectorTooltip("Seconds the minimap takes to unfold into the full-screen view.")]
    [InspectorRange(0.05f, 1.5f)]
    public float ExpandDuration = 0.42f;

    [InspectorTooltip("Easing curve of the unfold/collapse animation.")]
    public MinimapExpandCurve ExpandCurve = MinimapExpandCurve.EaseInOut;

    [InspectorTooltip("Minimap zoom factor while the full-screen view is open.")]
    [InspectorRange(0.1f, 1f)]
    public float FullscreenZoom = 0.45f;

    private UIDocument? _document;
    private GameObject? _car;
    private GameObject? _parentCar;
    private GameObject? _camera;
    private const float PresentedSampleWindow = 0.25f;

    private float _fps = 60f;
    private float _presentedFps = 60f;
    private float _presentedTime;
    private ulong _previousPresented;
    private float _nextScan;
    private float _nextText;
    private bool _expanded;
    private int _mapBackendRevision = -1;
    private float _expand;
    private float _panelWidth = CollapsedWidth;
    private float _panelHeight = CollapsedHeight;
    private float _anchorX = CollapsedWidth * 0.5f;
    private float _anchorY = CollapsedHeight * 0.5f + AnchorDrop;
    private float _scale = 2.4f;
    private float _easeBlend;
    private readonly List<MapMarker> _markers = [];
    private readonly List<PlayerMarker> _players = [];

    private const float CollapsedWidth = 280f;
    private const float CollapsedHeight = 168f;
    private const float CollapsedMargin = 28f;
    private const float FullscreenMargin = 0f;
    private const float CollapsedRadius = 18f;
    private const float AnchorDrop = 34f;
    private const float CarMarkerHalf = 7f;
    private const float MinimumMarkerPixels = 3.5f;
    private const string MapObjectParent = "MapObjects";
    private const string MapPlayerParent = "MapPlayers";
    private const float PlayerMarkerRadius = 10f;

    private sealed class MapMarker
    {
        public GameObject? Target;
        public string Element = string.Empty;
        public readonly List<Vector2> WorldOutline = [];
        public Vector3 Albedo;
        public float[] PointBuffer = new float[64];
        public float[] LastPointBuffer = [];
        public int LastPointCount;
        public float LastPositionX;
        public float LastPositionY;
        public Vector3 CachedAlbedo;
        public Vector3 CachedFill;
        public Vector3 CachedStroke;
        public Vector3 LastFill;
        public Vector3 LastStroke;
        public bool HasPoints;
        public bool HasPosition;
        public bool HasColor;
        public bool HasFill;
        public bool HasStroke;
        public bool HasVisibility;
        public bool LastVisibility;
    }

    private sealed class PlayerMarker
    {
        public GameObject? Target;
        public string Dot = string.Empty;
        public string Arc = string.Empty;
    }

    private InputActionAsset Actions => VehicleInput.Get(Scene, InputActions).Actions;

    public override void OnStart()
    {
        _document = Ui.Resolve(Scene)?.GetComponent<UIDocument>()
            ?? Owner.GetComponent<UIDocument>()
            ?? Find("HUD")?.GetComponent<UIDocument>();

        for (GameObject? parent = Owner.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent.GetComponent<CarController>() is not null)
            {
                _parentCar = parent;
                break;
            }
        }
        _car = _parentCar ?? Scene.FindWithTag("Player");
        _camera = Camera.Resolve(Scene) ?? Scene.FindWithTag("Camera") ?? Find("Main Camera");
        _mapBackendRevision = _document?.BackendRevision ?? -1;
        UpdateExpand();
        ScanScene();
    }

    public override void OnUpdate()
    {
        if (_document is null)
            return;
        _car = _parentCar ?? Scene.FindWithTag("Player");

        if (_mapBackendRevision != _document.BackendRevision)
        {
            _mapBackendRevision = _document.BackendRevision;
            _markers.Clear();
            _players.Clear();
            ScanScene();
        }

        if (Time.TotalTime >= _nextScan)
        {
            _nextScan = Time.TotalTime + 0.25f;
            ScanScene();
        }
        if (Time.TotalTime >= _nextText)
        {
            _nextText = Time.TotalTime + 0.1f;
            UpdateSpeedAndGauge();
        }

        UpdateExpand();
        DrawMap();
    }

    private void UpdateSpeedAndGauge()
    {
        UIDocument document = _document!;
        var manager = Scene.EnumerateHierarchy().SelectMany(o => o.Components.OfType<NetworkManager>()).FirstOrDefault();
        var steam = manager?.IsHost == true ? manager.Transport.Resolve<SteamTransport>(Scene) : null;
        bool showSteamId = steam is not null && steam.LocalSteamId != "0";
        document.SetVisible("SteamHostId", showSteamId);
        if (showSteamId)
            document.SetText("SteamHostId", $"SteamID: {steam!.LocalSteamId}");
        Vector3 velocity = _car is null ? Vector3.Zero
            : manager?.Mode == NetworkMode.Client && _car.GetComponent<NetworkTransform>() is { OwnerSimulatesPhysics: false } remote
                ? remote.LinearVelocity
                : Physics.GetLinearVelocity(_car);
        float speedKmh = velocity.Length * 3.6f;
        float displaySpeed = speedKmh < 0.5f ? 0f : speedKmh;
        document.SetText("SpeedValue", ((int)MathF.Round(displaySpeed)).ToString());

        float instant = Time.UnscaledDeltaTime > 0.0001f ? 1f / Time.UnscaledDeltaTime : _fps;
        _fps = MathUtil.Lerp(_fps, instant, MathUtil.Clamp(Time.UnscaledDeltaTime * 8f, 0f, 1f));
        document.SetText("FpsValue", ((int)MathF.Round(_fps)).ToString());
        UpdatePresentedFps(document);
    }

    private void UpdatePresentedFps(UIDocument document)
    {
        bool generating = Quality.ActiveFrameGeneration != QualityFrameGeneration.Off;
        ulong presented = Quality.PresentedFrames;
        float elapsed = Time.TotalTime - _presentedTime;
        if (_presentedTime > 0f && elapsed >= PresentedSampleWindow)
        {
            float rate = (presented - _previousPresented) / elapsed;
            _presentedFps = _presentedFps < 1f ? rate : MathUtil.Lerp(_presentedFps, rate, 0.4f);
            _previousPresented = presented;
            _presentedTime = Time.TotalTime;
        }
        else if (_presentedTime <= 0f)
        {
            _previousPresented = presented;
            _presentedTime = Time.TotalTime;
        }
        document.SetVisible("FpsTotalLabel", generating);
        document.SetVisible("FpsTotalValue", generating);
        if (generating)
            document.SetText("FpsTotalValue", ((int)MathF.Round(_presentedFps)).ToString());
    }

    private void UpdateExpand()
    {
        UIDocument document = _document!;
        if (!Input.CursorCaptureSuppressed && Actions.IsPressed("Hud.Toggle"))
        {
            _expanded = !_expanded;
            document.RequestSmoothFrames(ExpandDuration + 0.2f);
        }

        float target = _expanded ? 1f : 0f;
        float step = ExpandDuration > 0.01f ? Time.UnscaledDeltaTime / ExpandDuration : 1f;
        float remaining = target - _expand;
        _expand = MathF.Abs(remaining) <= step ? target : _expand + MathF.Sign(remaining) * step;

        float curve = EvaluateCurve(MathUtil.Clamp(_expand, 0f, 1f), ExpandCurve);
        float eased = curve;
        float clamped = MathUtil.Clamp(curve, 0f, 1f);
        _easeBlend = clamped;
        float fullWidth = CollapsedWidth;
        float fullHeight = CollapsedHeight;
        if (eased != 0f)
        {
            float rootWidth = document.GetActualWidth("HudRoot") ?? CollapsedWidth + CollapsedMargin * 2f;
            float rootHeight = document.GetActualHeight("HudRoot") ?? CollapsedHeight + CollapsedMargin * 2f;
            fullWidth = MathF.Max(rootWidth - FullscreenMargin * 2f, CollapsedWidth);
            fullHeight = MathF.Max(rootHeight - FullscreenMargin * 2f, CollapsedHeight);
        }
        _panelWidth = MathUtil.Lerp(CollapsedWidth, fullWidth, eased);
        _panelHeight = MathUtil.Lerp(CollapsedHeight, fullHeight, eased);
        _anchorX = _panelWidth * 0.5f;
        _anchorY = MathUtil.Lerp(CollapsedHeight * 0.5f + AnchorDrop, _panelHeight * 0.5f, eased);

        float baseScale = MathF.Max(MapPixelsPerMeter, 0.01f);
        _scale = MathUtil.Lerp(baseScale, baseScale * MathUtil.Clamp(FullscreenZoom, 0.1f, 1f), eased);
        if (_scale <= 0f)
            _scale = baseScale;

        document.SetSize("MapPanel", _panelWidth, _panelHeight);
        float margin = MathUtil.Lerp(CollapsedMargin, FullscreenMargin, eased);
        document.SetMargin("MapPanel", margin, 0f, 0f, margin);
        document.SetCornerRadius("MapSurface", MathUtil.Lerp(CollapsedRadius, 0f, clamped));

        float chromeOpacity = 1f - clamped;
        document.SetOpacity("FpsBadge", chromeOpacity);
        document.SetOpacity("SpeedPanel", chromeOpacity);
        document.SetOpacity("NorthBadge", chromeOpacity);
    }

    private static float EvaluateCurve(float t, MinimapExpandCurve curve)
    {
        switch (curve)
        {
            case MinimapExpandCurve.Linear:
                return t;
            case MinimapExpandCurve.Smooth:
                return t * t * (3f - 2f * t);
            case MinimapExpandCurve.EaseOutBack:
            {
                const float Overshoot = 1.4f;
                float shifted = t - 1f;
                return 1f + (Overshoot + 1f) * shifted * shifted * shifted + Overshoot * shifted * shifted;
            }
            default:
                return t < 0.5f
                    ? 4f * t * t * t
                    : 1f - MathF.Pow(-2f * t + 2f, 3f) * 0.5f;
        }
    }

    private void ScanScene()
    {
        UIDocument? document = _document;
        if (document is null)
            return;

        GameObject[] remotePlayers = Scene.EnumerateHierarchy().Where(IsRemotePlayer).ToArray();
        UpdatePlayerMarkers(document, remotePlayers);
        List<(GameObject Target, Vector2 Size, Vector3 Albedo)> found = [];
        foreach (GameObject gameObject in Scene.EnumerateHierarchy())
        {
            if (!gameObject.IsActiveInHierarchy)
                continue;
            if (IsVehicleGeometry(gameObject))
                continue;
            if (!SceneQuery.TryGetFootprint(gameObject, out SceneFootprint footprint, includeChildren: false))
                continue;
            found.Add((gameObject, footprint.SizeXZ, footprint.Albedo));
        }
        found.Sort(static (left, right) =>
            (right.Size.X * right.Size.Y).CompareTo(left.Size.X * left.Size.Y));

        for (int index = 0; index < found.Count; index++)
        {
            if (index >= _markers.Count)
            {
                string element = $"MapShape{index}";
                if (!document.AddPolygon(MapObjectParent, element))
                    continue;
                _markers.Add(new MapMarker { Element = element });
            }
            MapMarker marker = _markers[index];
            marker.Target = found[index].Target;
            marker.Albedo = found[index].Albedo;
            SceneQuery.TryGetOutline(marker.Target!, marker.WorldOutline, includeChildren: false);
        }
        for (int index = found.Count; index < _markers.Count; index++)
        {
            _markers[index].Target = null;
            _markers[index].WorldOutline.Clear();
            SetMarkerVisible(document, _markers[index], false);
        }
    }

    private void DrawMap()
    {
        UIDocument document = _document!;
        if (_car is null)
            return;

        Vector3 carPosition = _car.Transform.Position;
        Vector2 origin = new(carPosition.X, carPosition.Z);
        Vector2 cameraForward = _camera is not null
            ? PlanarDirection(_camera.Transform.Forward)
            : PlanarDirection(_car.Transform.Forward);
        if (cameraForward.LengthSquared < 0.000001f)
            cameraForward = PlanarDirection(_car.Transform.Forward);
        if (cameraForward.LengthSquared < 0.000001f)
            cameraForward = new Vector2(0f, -1f);
        cameraForward = cameraForward.Normalized;

        float cameraAngle = MathF.Atan2(cameraForward.X, -cameraForward.Y);
        float blend = MathUtil.Clamp(_easeBlend, 0f, 1f);
        float mapAngle = cameraAngle + MathF.IEEERemainder(-cameraAngle, MathF.PI * 2f) * blend;
        Vector2 forward = new(MathF.Sin(mapAngle), -MathF.Cos(mapAngle));
        Vector2 right = new(-forward.Y, forward.X);

        for (int index = 0; index < _markers.Count; index++)
            DrawMarker(document, _markers[index], origin, forward, right, _scale);

        DrawPlayers(document, origin, forward, right, mapAngle);
        UpdateCarMarker(document, mapAngle);
        UpdateCompass(document, forward, right);
    }

    private bool IsVehicleGeometry(GameObject gameObject)
    {
        for (GameObject? current = gameObject; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, _car) || current.GetComponent<CarController>() is not null ||
                string.Equals(current.Tag, "Player", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(current.Tag, "OtherPlayer", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private bool IsRemotePlayer(GameObject gameObject)
    {
        if (!gameObject.IsActiveInHierarchy || ReferenceEquals(gameObject, _car))
            return false;
        NetworkIdentity? identity = gameObject.GetComponent<NetworkIdentity>();
        int localOwner = _car?.GetComponent<NetworkIdentity>()?.OwnerId ?? 0;
        return identity is { Enabled: true, OwnerId: > 0 } && identity.OwnerId != localOwner &&
            gameObject.GetComponent<NetworkTransform>() is { Enabled: true } &&
            gameObject.GetComponent<CarController>() is not null;
    }

    private void UpdatePlayerMarkers(UIDocument document, GameObject[] players)
    {
        for (int index = 0; index < players.Length; index++)
        {
            if (index >= _players.Count)
            {
                string dot = $"MapPlayerDot{index}";
                string arc = $"MapPlayerArc{index}";
                if (!document.AddEllipse(MapPlayerParent, dot))
                    break;
                if (!document.AddPolygon(MapPlayerParent, arc))
                {
                    document.RemoveElement(dot);
                    break;
                }
                document.SetSize(dot, 7f, 7f);
                document.SetFill(dot, 0.35f, 0.76f, 1f, 1f);
                document.SetSize(arc, PlayerMarkerRadius * 2f, PlayerMarkerRadius * 2f);
                document.SetPoints(arc, CreatePlayerArc());
                document.SetFill(arc, 0.35f, 0.76f, 1f, 1f);
                _players.Add(new PlayerMarker { Dot = dot, Arc = arc });
            }
            _players[index].Target = players[index];
        }
        for (int index = players.Length; index < _players.Count; index++)
        {
            _players[index].Target = null;
            document.SetVisible(_players[index].Dot, false);
            document.SetVisible(_players[index].Arc, false);
        }
    }

    private static float[] CreatePlayerArc()
    {
        const int segments = 16;
        const float thickness = 1.8f;
        float[] points = new float[(segments + 1) * 4];
        for (int i = 0; i <= segments; i++)
        {
            float angle = MathF.PI + MathF.PI * i / segments;
            float cosine = MathF.Cos(angle);
            float sine = MathF.Sin(angle);
            points[i * 2] = PlayerMarkerRadius + cosine * PlayerMarkerRadius;
            points[i * 2 + 1] = PlayerMarkerRadius + sine * PlayerMarkerRadius;
            int inner = (segments * 2 + 1 - i) * 2;
            points[inner] = PlayerMarkerRadius + cosine * (PlayerMarkerRadius - thickness);
            points[inner + 1] = PlayerMarkerRadius + sine * (PlayerMarkerRadius - thickness);
        }
        return points;
    }

    private void DrawPlayers(UIDocument document, Vector2 origin, Vector2 forward, Vector2 right, float mapAngle)
    {
        foreach (PlayerMarker marker in _players)
        {
            GameObject? player = marker.Target;
            if (player is null || !IsRemotePlayer(player) || !ReferenceEquals(Scene.FindById(player.Id), player))
            {
                document.SetVisible(marker.Dot, false);
                document.SetVisible(marker.Arc, false);
                continue;
            }
            Vector3 position = player.Transform.Position;
            Vector2 point = Project(new Vector2(position.X, position.Z), origin, forward, right, _scale);
            Vector2 direction = PlanarDirection(player.Transform.Forward);
            float angle = MathF.Atan2(direction.X, -direction.Y);
            document.SetPosition(marker.Dot, point.X - 3.5f, point.Y - 3.5f);
            document.SetPosition(marker.Arc, point.X - PlayerMarkerRadius, point.Y - PlayerMarkerRadius);
            document.SetRotation(marker.Arc, (angle - mapAngle) * MathUtil.RadToDeg);
            document.SetVisible(marker.Dot, true);
            document.SetVisible(marker.Arc, true);
        }
    }

    private void UpdateCarMarker(UIDocument document, float mapAngle)
    {
        Vector2 carForward = PlanarDirection(_car!.Transform.Forward);
        float carAngle = MathF.Atan2(carForward.X, -carForward.Y);
        document.SetPosition("CarMarker", _anchorX - CarMarkerHalf, _anchorY - CarMarkerHalf);
        document.SetRotation("CarMarker", (carAngle - mapAngle) * MathUtil.RadToDeg);
    }

    private void UpdateCompass(UIDocument document, Vector2 forward, Vector2 right)
    {
        Vector2 north = new(0f, -1f);
        float lateral = north.X * right.X + north.Y * right.Y;
        float forwardAxis = north.X * forward.X + north.Y * forward.Y;
        Vector2 direction = new(lateral, -forwardAxis);
        if (direction.LengthSquared < 0.000001f)
        {
            document.SetVisible("NorthBadge", false);
            return;
        }
        float tX = direction.X > 0.0001f ? (_panelWidth - 14f - _anchorX) / direction.X
                 : direction.X < -0.0001f ? -(_anchorX - 14f) / direction.X
                 : float.MaxValue;
        float tY = direction.Y > 0.0001f ? (_panelHeight - 14f - _anchorY) / direction.Y
                 : direction.Y < -0.0001f ? -(_anchorY - 14f) / direction.Y
                 : float.MaxValue;
        float t = MathF.Min(tX, tY);
        Vector2 position = new(_anchorX + direction.X * t, _anchorY + direction.Y * t);
        document.SetVisible("NorthBadge", true);
        document.SetPosition("NorthBadge", position.X - 9f, position.Y - 9f);
    }

    private void DrawMarker(UIDocument document, MapMarker marker, Vector2 origin, Vector2 forward, Vector2 right, float scale)
    {
        ReadOnlySpan<Vector2> outline = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(marker.WorldOutline);
        if (outline.Length < 3)
        {
            SetMarkerVisible(document, marker, false);
            return;
        }

        int needed = outline.Length * 2;
        if (marker.PointBuffer.Length < needed)
            marker.PointBuffer = new float[needed];
        Span<float> points = marker.PointBuffer.AsSpan(0, needed);
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;
        for (int index = 0; index < outline.Length; index++)
        {
            Vector2 point = Project(outline[index], origin, forward, right, scale);
            points[index * 2] = point.X;
            points[index * 2 + 1] = point.Y;
            minX = MathF.Min(minX, point.X);
            minY = MathF.Min(minY, point.Y);
            maxX = MathF.Max(maxX, point.X);
            maxY = MathF.Max(maxY, point.Y);
        }
        if (maxX - minX < MinimumMarkerPixels || maxY - minY < MinimumMarkerPixels)
        {
            float padX = MathF.Max((MinimumMarkerPixels - (maxX - minX)) * 0.5f, 0f);
            float padY = MathF.Max((MinimumMarkerPixels - (maxY - minY)) * 0.5f, 0f);
            minX -= padX;
            minY -= padY;
            for (int index = 0; index < outline.Length; index++)
            {
                points[index * 2] += padX;
                points[index * 2 + 1] += padY;
            }
        }
        for (int index = 0; index < outline.Length; index++)
        {
            points[index * 2] -= minX;
            points[index * 2 + 1] -= minY;
        }

        SetMarkerPoints(document, marker, points);
        SetMarkerColors(document, marker);
        SetMarkerVisible(document, marker, true);
        if (!marker.HasPosition || marker.LastPositionX != minX || marker.LastPositionY != minY)
        {
            document.SetPosition(marker.Element, minX, minY);
            marker.LastPositionX = minX;
            marker.LastPositionY = minY;
            marker.HasPosition = true;
        }
    }

    private static void SetMarkerPoints(UIDocument document, MapMarker marker, ReadOnlySpan<float> points)
    {
        bool unchanged = marker.HasPoints && marker.LastPointCount == points.Length;
        if (unchanged)
        {
            ReadOnlySpan<float> previous = marker.LastPointBuffer.AsSpan(0, marker.LastPointCount);
            for (int index = 0; index < points.Length; index++)
            {
                if (points[index] == previous[index])
                    continue;
                unchanged = false;
                break;
            }
        }
        if (unchanged)
            return;

        document.SetPoints(marker.Element, points);
        if (marker.LastPointBuffer.Length < points.Length)
            Array.Resize(ref marker.LastPointBuffer, points.Length);
        points.CopyTo(marker.LastPointBuffer);
        marker.LastPointCount = points.Length;
        marker.HasPoints = true;
    }

    private static void SetMarkerColors(UIDocument document, MapMarker marker)
    {
        if (!marker.HasColor || marker.CachedAlbedo != marker.Albedo)
        {
            marker.CachedAlbedo = marker.Albedo;
            marker.CachedFill = ToDisplayColor(marker.Albedo);
            marker.CachedStroke = new Vector3(
                MathF.Min(marker.CachedFill.X * 1.3f, 1f),
                MathF.Min(marker.CachedFill.Y * 1.3f, 1f),
                MathF.Min(marker.CachedFill.Z * 1.3f, 1f));
            marker.HasColor = true;
        }

        if (!marker.HasFill || marker.LastFill != marker.CachedFill)
        {
            document.SetFill(marker.Element, marker.CachedFill.X, marker.CachedFill.Y, marker.CachedFill.Z, 0.14f);
            marker.LastFill = marker.CachedFill;
            marker.HasFill = true;
        }
        if (!marker.HasStroke || marker.LastStroke != marker.CachedStroke)
        {
            document.SetStroke(marker.Element, marker.CachedStroke.X, marker.CachedStroke.Y, marker.CachedStroke.Z, 0.95f, 1f);
            marker.LastStroke = marker.CachedStroke;
            marker.HasStroke = true;
        }
    }

    private static void SetMarkerVisible(UIDocument document, MapMarker marker, bool visible)
    {
        if (marker.HasVisibility && marker.LastVisibility == visible)
            return;
        document.SetVisible(marker.Element, visible);
        marker.LastVisibility = visible;
        marker.HasVisibility = true;
    }

    private Vector2 Project(Vector2 world, Vector2 origin, Vector2 forward, Vector2 right, float scale)
    {
        Vector2 delta = world - origin;
        float lateral = delta.X * right.X + delta.Y * right.Y;
        float forwardAxis = delta.X * forward.X + delta.Y * forward.Y;
        return new Vector2(_anchorX + lateral * scale, _anchorY - forwardAxis * scale);
    }

    private static Vector2 PlanarDirection(Vector3 direction) => new(direction.X, direction.Z);

    private static Vector3 ToDisplayColor(Vector3 linear)
    {
        float luma = 0.2126f * linear.X + 0.7152f * linear.Y + 0.0722f * linear.Z;
        if (luma <= 0.02f)
            return new Vector3(0.55f, 0.57f, 0.62f);
        return new Vector3(
            MathF.Pow(MathUtil.Clamp(linear.X, 0f, 1f), 1f / 2.2f),
            MathF.Pow(MathUtil.Clamp(linear.Y, 0f, 1f), 1f / 2.2f),
            MathF.Pow(MathUtil.Clamp(linear.Z, 0f, 1f), 1f / 2.2f)) * 0.85f;
    }
}
