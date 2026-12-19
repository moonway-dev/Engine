using Engine.Platform;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Engine.Scripting;

public sealed class ChessBoardView : ScriptBehaviour
{
    public GameObject? Game;
    public GameObject? Director;
    public GameObject? CameraRig;
    public string ModelKey = "Models/chess.glb";
    public string MaterialFolder = "Materials/Chess";

    [InspectorRange(1f, 30f)]
    public float SquareSize = 7.1725f;
    [InspectorRange(0.3f, 3f)]
    public float AnimationSpeed = 1f;
    [InspectorRange(0f, 2f)]
    public float EffectScale = 1f;

    private const float DesignSquare = 0.5f;
    private const float ModelSquare = 35.8625f;
    private const float ModelBaseY = -8.45f;
    private const int MaxMarkers = 32;

    private sealed record PieceModel(string Body, string Accent, float CenterX, float CenterZ, float Height, float Radius);

    private static readonly PieceModel[] WhiteModels = new PieceModel[6];
    private static readonly PieceModel[] BlackModels = new PieceModel[6];
    private static readonly float[] TypeWidth = [1f, 1f, 1f, 0.84f, 1f, 1f];
    private static readonly float[] TypeHeight = [1f, 1f, 1f, 0.96f, 1f, 1f];

    private sealed class PieceView
    {
        public GameObject Root = null!;
        public GameObject Mesh = null!;
        public byte Piece;
        public int Square = -1;
        public bool OnBoard;
        public bool Locked;
        public Vector3 Position;
        public Vector3 Scale = Vector3.One;
        public Vector3 Model = Vector3.One;
        public float Yaw;
        public float Pitch;
        public float Roll;
        public Quaternion? Orientation;
        public float Height;
        public float Radius;
        public bool Busy;
        public float Hover;
    }

    private sealed class Tween
    {
        public PieceView Piece = null!;
        public float Delay;
        public float Elapsed;
        public float Duration = 1f;
        public Action<PieceView, float> Apply = null!;
        public Action? Done;
    }

    private sealed class EffectTween
    {
        public GameObject Object = null!;
        public float Elapsed;
        public float Duration = 1f;
        public Action<GameObject, float> Apply = null!;
    }

    static ChessBoardView()
    {
        WhiteModels[0] = new("Circle_white_0#0", "Circle_Coppper_0#1", -89.93f, -89.985f, 49.5f, 13.9f);
        WhiteModels[1] = new("Circle.009_white_0#56", "Circle.009_Coppper_0#57", 90.095f, -125.69f, 46.54f, 13.8f);
        WhiteModels[2] = new("Circle.003_white_0#40", "Circle.003_Coppper_0#41", 53.835f, -125.705f, 66.07f, 15.8f);
        WhiteModels[3] = new("Circle.001_white_0#32", "Circle.001_Coppper_0#33", 126.265f, -125.705f, 44.24f, 15.9f);
        WhiteModels[4] = new("Circle.007_white_0#52", "Circle.007_Coppper_0#53", 17.96f, -125.705f, 66.38f, 16.8f);
        WhiteModels[5] = new("Circle.008_white_0#49", "Circle.008_Coppper_0#48", -17.67f, -125.705f, 78.54f, 16.8f);
        BlackModels[0] = new("Circle.011_black_0#2", "Circle.011_gold_0#3", -125.34f, 89.985f, 49.5f, 13.9f);
        BlackModels[1] = new("Circle.030_black_0#58", "Circle.030_Coppper_0#59", 90.095f, 125.69f, 46.54f, 13.8f);
        BlackModels[2] = new("Circle.027_black_0#44", "Circle.027_Coppper_0#45", 53.835f, 125.705f, 66.07f, 15.8f);
        BlackModels[3] = new("Circle.026_black_0#34", "Circle.026_Coppper_0#35", 126.265f, 125.705f, 44.24f, 15.9f);
        BlackModels[4] = new("Circle.035_black_0#54", "Circle.035_Coppper_0#55", 17.96f, 125.705f, 66.38f, 16.8f);
        BlackModels[5] = new("Circle.029_black_0#51", "Circle.029_Coppper_0#50", -17.67f, 125.705f, 78.54f, 16.8f);
    }

    private readonly ChessPosition _board = new();
    private readonly List<PieceView> _pieces = [];
    private readonly Dictionary<int, PieceView> _bySquare = [];
    private readonly List<Tween> _tweens = [];
    private readonly List<Tween> _finished = [];
    private readonly List<EffectTween> _effects = [];
    private readonly List<ParticleSystem> _sparks = [];
    private readonly List<ParticleSystem> _dust = [];
    private readonly List<Engine.Scene.Light> _flashes = [];
    private readonly float[] _flashDecay = new float[3];
    private readonly int[] _captured = new int[2];
    private readonly List<GameObject> _targetMarkers = [];
    private readonly GameObject[] _lastMarkers = new GameObject[2];
    private ChessGame? _game;
    private ChessDirector? _director;
    private Engine.Scene.Camera? _camera;
    private GameObject? _piecesRoot;
    private GameObject? _markersRoot;
    private GameObject? _effectsRoot;
    private GameObject _selectMarker = null!;
    private GameObject _checkMarker = null!;
    private float _scale;
    private float _design;
    private float _minScale;
    private int _seenVersion = -1;
    private ChessGameResult _seenResult = ChessGameResult.Ongoing;
    private int _selected = -1;
    private int _hover = -1;
    private bool _dragging;
    private Vector3 _dragVelocity;
    private Vector3 _lastDragPosition;
    private AssetReference _markerMove = new(string.Empty);
    private AssetReference _markerCapture = new(string.Empty);
    private int _sparkIndex;
    private int _dustIndex;
    private bool _built;
    private PieceView? _floatPiece;
    private float _floatUntil;

    public bool IsAnimating => _tweens.Count > 0 || _dragging;
    public bool InCheck => _game is { Snapshot.IsOver: false } && _board.InCheck(_board.Turn);
    public float Unit { get; private set; } = 1f;

    public override void OnStart()
    {
        Instance = this;
        Unit = SquareSize / DesignSquare;
        _scale = SquareSize / ModelSquare;
        _design = DesignSquare / ModelSquare;
        _minScale = MathF.Min(0.02f / _scale, 1f);
        _game = Game?.GetComponent<ChessGame>();
        _director = Director?.GetComponent<ChessDirector>();
        _camera = CameraRig?.GetComponent<Engine.Scene.Camera>() ?? Scene.FindComponent<Engine.Scene.Camera>();
        _piecesRoot = CreateRoot("Pieces", Owner);
        _markersRoot = CreateRoot("Markers", Owner);
        _piecesRoot.Transform.LocalScale = Vector3.One * Unit;
        _markersRoot.Transform.LocalScale = Vector3.One * Unit;
        _effectsRoot = CreateRoot("Effects", Owner);
        _selectMarker = CreateMarker("MarkerSelect", "Select", DesignSquare);
        _checkMarker = CreateMarker("MarkerCheck", "Check", DesignSquare);
        for (int i = 0; i < MaxMarkers; i++)
            _targetMarkers.Add(CreateMarker("MarkerMove", $"Target{i}", 0.16f));
        for (int i = 0; i < 2; i++)
            _lastMarkers[i] = CreateMarker("MarkerLast", $"Last{i}", DesignSquare);
        for (int i = 0; i < 4; i++)
        {
            _sparks.Add(CreateBurst($"Sparks{i}", "Materials/Effects/Spark.mat", ParticleBlendMode.Additive, 180, 0.9f, 3.2f, 0.055f, new Color(1f, 0.84f, 0.42f), new Color(1f, 0.98f, 0.8f), 6f));
            _dust.Add(CreateBurst($"Dust{i}", "Materials/Effects/Dust.mat", ParticleBlendMode.Alpha, 90, 1.1f, 1.4f, 0.24f, new Color(0.62f, 0.58f, 0.52f, 0.55f), new Color(0.78f, 0.74f, 0.66f, 0.4f), 0.6f));
        }
        _markerMove = new AssetReference($"{MaterialFolder}/MarkerMove.mat");
        _markerCapture = new AssetReference($"{MaterialFolder}/MarkerCapture.mat");
        foreach (List<ParticleSystem> pool in new[] { _sparks, _dust })
        {
            foreach (ParticleSystem system in pool)
            {
                system.Transform.Position = new Vector3(0f, -12f * Unit, 0f);
                system.Emit(1);
            }
        }
        for (int i = 0; i < 3; i++)
        {
            GameObject light = CreateRoot($"Flash{i}", _effectsRoot);
            Engine.Scene.Light component = light.AddComponent<Engine.Scene.Light>();
            component.Kind = LightKind.Point;
            component.Intensity = 0f;
            component.Range = 5f * Unit;
            _flashes.Add(component);
        }
    }

    public override void OnUpdate()
    {
        if (_game is null)
            return;
        float dt = Math.Clamp(Time.DeltaTime, 0f, 0.1f) * (_director?.TimeScale ?? 1f) * AnimationSpeed;
        UpdateTweens(dt);
        UpdateEffects(dt);
        SyncState();
        UpdateInput(dt);
        UpdateMarkers();
    }

    public override void OnDisable()
    {
        _tweens.Clear();
        _effects.Clear();
    }

    internal static ChessBoardView? Instance;

    private Vector3 SquarePos(int square) =>
        new((3.5f - (square & 7)) * DesignSquare, 0f, ((square >> 3) - 3.5f) * DesignSquare);

    private static Vector3 StaticSquarePos(int square) => Instance?.SquarePos(square) ?? Vector3.Zero;

    private GameObject CreateRoot(string name, GameObject? parent)
    {
        GameObject root = Scene.CreateObject(name, parent);
        root.Transform.LocalPosition = Vector3.Zero;
        root.Transform.LocalScale = Vector3.One;
        root.Transform.LocalRotation = Quaternion.Identity;
        return root;
    }

    private GameObject CreateMarker(string material, string name, float size)
    {
        GameObject marker = CreateRoot(name, _markersRoot);
        MeshRenderer renderer = marker.AddComponent<MeshRenderer>();
        renderer.ResourceKey = "unit_box";
        renderer.MaterialAsset = new AssetReference($"{MaterialFolder}/{material}.mat");
        marker.Transform.LocalScale = new Vector3(size, 0.012f, size);
        marker.Active = false;
        return marker;
    }

    private ParticleSystem CreateBurst(string name, string material, ParticleBlendMode blend, int max, float lifetime, float speed, float size, Color colorA, Color colorB, float gravity)
    {
        GameObject obj = CreateRoot(name, _effectsRoot);
        ParticleSystem system = obj.AddComponent<ParticleSystem>();
        ParticleMainModule main = system.Main;
        main.Duration = 1f;
        main.Looping = false;
        main.PlayOnAwake = false;
        main.StartLifetime = ParticleCurve.ConstantValue(lifetime * 0.55f, lifetime);
        main.StartSpeed = ParticleCurve.ConstantValue(speed * 0.35f * Unit, speed * Unit);
        main.StartSize = ParticleCurve.ConstantValue(size * 0.6f * Unit, size * Unit);
        main.StartRotation = ParticleCurve.ConstantValue(0f, MathUtil.TwoPi);
        main.StartColor = new ParticleGradient { Mode = ParticleGradientMode.TwoColors, Color = colorA, ColorMax = colorB };
        main.GravityModifier = ParticleCurve.ConstantValue(gravity * Unit);
        main.SimulationSpace = ParticleSimulationSpace.World;
        main.MaxParticles = max;
        system.Emission.RateOverTime = ParticleCurve.ConstantValue(0f);
        system.Emission.RateOverDistance = ParticleCurve.ConstantValue(0f);
        system.Shape.Enabled = true;
        system.Shape.Shape = ParticleShapeType.Sphere;
        system.Shape.Radius = 0.07f * Unit;
        system.Shape.EmitFrom = ParticleShapeEmitFrom.Volume;
        system.ColorOverLifetime.Enabled = true;
        system.ColorOverLifetime.Color = ParticleGradient.FromKeys(Color.White, Color.White, 1f, 0f);
        system.SizeOverLifetime.Enabled = true;
        system.SizeOverLifetime.Size = ParticleCurve.FromCurve((0f, 1f), (1f, 0.25f));
        system.Renderer.Material = new AssetReference(material);
        system.Renderer.BlendMode = blend;
        system.Renderer.RenderMode = ParticleRenderMode.Billboard;
        system.Renderer.SortMode = ParticleSortMode.ByDistance;
        system.Renderer.MaxParticleSize = 1.5f;
        return system;
    }

    private PieceView CreatePiece(byte piece)
    {
        ChessSide side = Pieces.Side(piece);
        ChessPieceType type = Pieces.Type(piece);
        PieceModel model = (side == ChessSide.White ? WhiteModels : BlackModels)[(int)type - 1];
        GameObject root = CreateRoot($"{side}{type}", _piecesRoot);
        float width = TypeWidth[(int)type - 1];
        float height = TypeHeight[(int)type - 1];
        PieceView view = new()
        {
            Root = root,
            Piece = piece,
            Model = new Vector3(width, height, width),
            Height = model.Height * height * _design,
            Radius = model.Radius * width * _design
        };
        GameObject mesh = CreateRoot("Mesh", root);
        view.Mesh = mesh;
        mesh.Transform.LocalPosition = new Vector3(-model.CenterX, -ModelBaseY, -model.CenterZ);
        AddPart(mesh, model.Body, side == ChessSide.White ? "PieceWhite" : "PieceBlack");
        AddPart(mesh, model.Accent, side == ChessSide.White ? "AccentCopper" : "AccentGold");
        _pieces.Add(view);
        return view;
    }

    private void AddPart(GameObject mesh, string part, string material)
    {
        MeshRenderer renderer = mesh.AddComponent<MeshRenderer>();
        renderer.ResourceKey = ModelKey;
        renderer.PartId = part;
        renderer.MaterialAsset = new AssetReference($"{MaterialFolder}/{material}.mat");
    }

    private void Sync(PieceView piece)
    {
        piece.Root.Transform.LocalPosition = piece.Position;
        piece.Root.Transform.LocalRotation = piece.Orientation ?? Quaternion.FromAxisAngle(Vector3.UnitY, piece.Yaw)
            * Quaternion.FromAxisAngle(Vector3.UnitX, piece.Pitch)
            * Quaternion.FromAxisAngle(Vector3.UnitZ, piece.Roll);
        Vector3 scale = piece.Scale;
        piece.Root.Transform.LocalScale = new Vector3(MathF.Max(scale.X, _minScale) * piece.Model.X, MathF.Max(scale.Y, _minScale) * piece.Model.Y, MathF.Max(scale.Z, _minScale) * piece.Model.Z) * _design;
        piece.Mesh.Active = MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)) >= _minScale * 0.95f;
    }

    private void AddTween(PieceView piece, float delay, float duration, Action<PieceView, float> apply, Action? done = null)
    {
        _tweens.Add(new Tween { Piece = piece, Delay = delay, Duration = MathF.Max(duration, 0.01f), Apply = apply, Done = done });
        piece.Busy = true;
        if (ReferenceEquals(_floatPiece, piece))
            _floatPiece = null;
    }

    private void ClearTweens(PieceView piece)
    {
        for (int i = _tweens.Count - 1; i >= 0; i--)
            if (_tweens[i].Piece == piece)
                _tweens.RemoveAt(i);
        piece.Busy = false;
    }

    private void UpdateTweens(float dt)
    {
        _finished.Clear();
        for (int i = 0; i < _tweens.Count; i++)
        {
            Tween tween = _tweens[i];
            if (tween.Delay > 0f)
            {
                tween.Delay -= dt;
                continue;
            }
            tween.Elapsed += dt;
            float t = MathF.Min(tween.Elapsed / tween.Duration, 1f);
            tween.Apply(tween.Piece, t);
            if (t >= 1f)
                _finished.Add(tween);
        }
        for (int i = 0; i < _finished.Count; i++)
        {
            Tween tween = _finished[i];
            _tweens.Remove(tween);
            bool busy = false;
            for (int j = 0; j < _tweens.Count; j++)
                if (_tweens[j].Piece == tween.Piece)
                    busy = true;
            tween.Piece.Busy = busy;
            tween.Done?.Invoke();
        }
        for (int i = 0; i < _pieces.Count; i++)
            Sync(_pieces[i]);
    }

    private void UpdateEffects(float dt)
    {
        for (int i = _effects.Count - 1; i >= 0; i--)
        {
            EffectTween effect = _effects[i];
            effect.Elapsed += dt;
            float t = MathF.Min(effect.Elapsed / effect.Duration, 1f);
            effect.Apply(effect.Object, t);
            if (t >= 1f)
            {
                effect.Object.Destroy();
                _effects.RemoveAt(i);
            }
        }
        for (int i = 0; i < _flashes.Count; i++)
            if (_flashes[i].Intensity > 0f)
                _flashes[i].Intensity = MathF.Max(0f, _flashes[i].Intensity - dt * _flashDecay[i]);
    }

    private void SyncState()
    {
        int version = _game!.Version;
        if (version == _seenVersion)
            return;
        _seenVersion = version;
        ChessSnapshot snapshot = _game.Snapshot;
        if (!_built)
        {
            BuildAll(true);
            _seenResult = snapshot.Result;
            return;
        }
        List<ChessMove> moves = snapshot.Moves;
        if (moves.Count < _board.Moves.Count)
        {
            BuildAll(false);
            _seenResult = snapshot.Result;
            return;
        }
        if (moves.Count > _board.Moves.Count)
        {
            if (moves.Count - _board.Moves.Count > 1)
                BuildAll(false);
            else
                PlayMove(moves[^1], snapshot);
        }
        if (snapshot.Result != _seenResult)
            HandleResult(snapshot);
        _seenResult = snapshot.Result;
    }

    private void BuildAll(bool intro)
    {
        ClearAll();
        _board.Reset();
        for (int square = 0; square < 64; square++)
        {
            byte piece = _board.Board[square];
            if (piece == 0)
                continue;
            PieceView view = CreatePiece(piece);
            view.Square = square;
            view.OnBoard = true;
            view.Position = SquarePos(square);
            _bySquare[square] = view;
            if (intro)
            {
                float wave = ((square & 7) + (square >> 3)) * 0.05f + Random.Shared.NextSingle() * 0.05f;
                Vector3 position = view.Position;
                float height = 2.6f + Random.Shared.NextSingle() * 1.6f;
                view.Position = position + Vector3.Up * height;
                view.Scale = Vector3.One * 0.01f;
                AddTween(view, 1.0f + wave, 0.42f, (p, t) =>
                {
                    p.Position = position + Vector3.Up * (height * (1f - t * t));
                    p.Scale = Vector3.One * MathF.Min(1f, t * 6f);
                }, () => Land(view, 0.22f));
            }
            else
            {
                view.Scale = Vector3.One * 0.01f;
                float delay = ((square & 7) + (square >> 3)) * 0.02f;
                AddTween(view, delay, 0.35f, (p, t) => p.Scale = Vector3.One * MathF.Max(Ease.OutBack(t), 0.01f));
            }
        }
        _built = true;
        if (intro)
            _director?.PlayIntro();
        else
            _director?.ResetMood();
    }

    private void ClearAll()
    {
        _tweens.Clear();
        foreach (PieceView piece in _pieces)
            piece.Root.Destroy();
        _pieces.Clear();
        _bySquare.Clear();
        _captured[0] = _captured[1] = 0;
        _selected = -1;
        _dragging = false;
        _floatPiece = null;
    }

    private void PlayMove(ChessMove move, ChessSnapshot snapshot)
    {
        if (move.From > 63 || move.To > 63 || !_bySquare.TryGetValue(move.From, out PieceView? found) || found is null)
        {
            BuildAll(false);
            return;
        }
        PieceView mover = found;
        ChessSide side = Pieces.Side(mover.Piece);
        ChessPieceType type = Pieces.Type(mover.Piece);
        byte target = _board.Board[move.To];
        bool enPassant = type == ChessPieceType.Pawn && target == 0 && move.To == _board.EnPassant;
        bool castling = type == ChessPieceType.King && Math.Abs((move.To & 7) - (move.From & 7)) == 2;
        int victimSquare = target != 0 ? move.To : enPassant ? move.To + (side == ChessSide.White ? -8 : 8) : -1;
        PieceView? victim = null;
        if (victimSquare >= 0 && _bySquare.TryGetValue(victimSquare, out PieceView? captured) && captured is not null)
        {
            _bySquare.Remove(victimSquare);
            victim = captured;
        }
        _bySquare.Remove(move.From);
        _board.Make(move);
        mover.Square = move.To;
        mover.OnBoard = true;
        _bySquare[move.To] = mover;
        _selected = -1;
        _dragging = false;
        _floatPiece = null;
        ClearTweens(mover);
        Vector3 start = mover.Position;
        Vector3 end = SquarePos(move.To);
        bool fromAir = start.Y > 0.08f;
        float distance = Vector3.Distance(new Vector3(start.X, 0f, start.Z), end);
        float duration;
        float arc;
        float spin;
        float strength;
        float lean;
        Func<float, float> easing = Ease.InOutCubic;
        switch (type)
        {
            case ChessPieceType.Pawn:
                duration = 0.3f + distance * 0.1f;
                arc = 0.05f;
                spin = 0f;
                strength = 0.15f;
                lean = 0.16f;
                easing = Ease.OutCubic;
                break;
            case ChessPieceType.Knight:
                duration = 0.52f + distance * 0.04f;
                arc = 0.7f + distance * 0.1f;
                spin = MathUtil.TwoPi;
                strength = 0.55f;
                lean = 0.32f;
                easing = Ease.InOutSine;
                break;
            case ChessPieceType.Bishop:
                duration = 0.42f + distance * 0.08f;
                arc = 0.02f;
                spin = 0f;
                strength = 0.2f;
                lean = 0.2f;
                break;
            case ChessPieceType.Rook:
                duration = 0.4f + distance * 0.14f;
                arc = 0f;
                spin = 0f;
                strength = 0.62f;
                lean = 0.08f;
                easing = Ease.OutQuint;
                break;
            case ChessPieceType.Queen:
                duration = 0.5f + distance * 0.08f;
                arc = 0.14f;
                spin = MathUtil.TwoPi * 2f;
                strength = 0.3f;
                lean = 0.1f;
                break;
            default:
                duration = 0.52f + distance * 0.06f;
                arc = 0.04f;
                spin = 0f;
                strength = 0.32f;
                lean = 0.08f;
                break;
        }
        if (fromAir)
        {
            duration = 0.17f;
            arc = 0f;
            spin = 0f;
            lean = 0f;
            easing = Ease.InCubic;
            strength += 0.25f;
        }
        bool capture = victim is not null;
        if (capture)
        {
            duration = MathF.Max(duration, 0.55f);
            if (type != ChessPieceType.Knight)
                easing = Ease.InOutCubic;
        }
        float reach = victim is null || enPassant ? 0f : MathF.Min(mover.Radius + victim.Radius, distance * 0.7f);
        float contact = type == ChessPieceType.Knight ? 0.86f : Math.Clamp(1f - reach / MathF.Max(distance, 0.0001f), 0.3f, 0.9f);
        float launch = enPassant ? duration * 0.8f : duration * TimeAtFraction(easing, contact);
        float baseYaw = mover.Yaw;
        float basePitch = mover.Pitch;
        float baseRoll = mover.Roll;
        PieceView moverRef = mover;
        AddTween(mover, 0f, duration, (p, t) =>
        {
            float e = easing(t);
            p.Position = Vector3.Lerp(start, end, e) + Vector3.Up * (arc * MathF.Sin(MathF.PI * t));
            p.Yaw = baseYaw + spin * Ease.InOutCubic(t);
            p.Pitch = basePitch * (1f - t) + lean * MathF.Sin(MathF.PI * t);
            p.Roll = baseRoll * (1f - t) + (type == ChessPieceType.Rook ? MathF.Sin(t * 40f) * 0.02f * (1f - t) : 0f);
            float stretch = MathF.Sin(MathF.PI * t);
            p.Scale = new Vector3(1f - 0.1f * stretch, 1f + 0.2f * stretch, 1f - 0.1f * stretch);
        }, () =>
        {
            moverRef.Pitch = 0f;
            moverRef.Roll = 0f;
            moverRef.Yaw = 0f;
            Land(moverRef, strength);
            Impact(end, strength, !capture);
            if (move.Promotion != 0)
                Promote(moverRef, side, (ChessPieceType)move.Promotion, end);
            AfterMove(snapshot, checkDelay: capture ? 0.7f : 0.05f);
        });
        if (victim is not null)
        {
            Vector3 struck = victim.Position;
            LaunchVictim(victim, start, end, launch, () => CaptureImpact(struck, strength));
        }
        if (castling)
        {
            bool kingside = (move.To & 7) > (move.From & 7);
            int rookFrom = kingside ? move.From + 3 : move.From - 4;
            int rookTo = kingside ? move.From + 1 : move.From - 1;
            if (rookFrom is >= 0 and < 64 && _bySquare.TryGetValue(rookFrom, out PieceView? rook) && rook is not null)
            {
                _bySquare.Remove(rookFrom);
                rook.Square = rookTo;
                _bySquare[rookTo] = rook;
                Vector3 rookStart = rook.Position;
                Vector3 rookEnd = SquarePos(rookTo);
                PieceView rookRef = rook;
                AddTween(rook, 0.18f, 0.42f, (p, t) =>
                {
                    p.Position = Vector3.Lerp(rookStart, rookEnd, Ease.InOutCubic(t)) + Vector3.Up * (0.34f * MathF.Sin(MathF.PI * t));
                    float stretch = MathF.Sin(MathF.PI * t);
                    p.Scale = new Vector3(1f - 0.08f * stretch, 1f + 0.16f * stretch, 1f - 0.08f * stretch);
                }, () => Land(rookRef, 0.45f));
            }
        }
        if (_director is null)
            return;
        if (!capture && move.Promotion == 0)
            _director.PlayFollow(() => moverRef.Position + Vector3.Up * (moverRef.Height * 0.5f), duration);
        else
            _director.PlayCapture(start, end, type, launch, duration + 0.8f, capture ? 1f : 0.8f, () => moverRef.Position + Vector3.Up * (moverRef.Height * 0.5f));
    }

    private void AfterMove(ChessSnapshot snapshot, float checkDelay)
    {
        bool check = _board.InCheck(_board.Turn);
        if (check && _bySquare.TryGetValue(_board.KingSquare(_board.Turn), out PieceView? king) && king is not null)
        {
            PieceView kingRef = king;
            AddTween(king, checkDelay, snapshot.IsOver ? 0.4f : 0.7f, (p, t) =>
            {
                float wave = MathF.Sin(t * MathF.PI * 5f);
                p.Roll = wave * 0.14f * (1f - t);
                p.Scale = new Vector3(1f + 0.04f * MathF.Abs(wave), 1f - 0.04f * MathF.Abs(wave), 1f + 0.04f * MathF.Abs(wave));
            }, () =>
            {
                kingRef.Roll = 0f;
                kingRef.Scale = Vector3.One;
            });
            if (!snapshot.IsOver)
                _director?.PlayCheck(SquarePos(king.Square) + Vector3.Up * 0.1f);
        }
        if (snapshot.IsOver)
        {
            _selected = -1;
            if (snapshot.Result == ChessGameResult.Draw)
                DrawBow();
            else
                Finish(snapshot, 0.45f);
        }
    }

    private void HandleResult(ChessSnapshot snapshot)
    {
        if (snapshot.Result == ChessGameResult.Ongoing)
        {
            _director?.ResetMood();
            return;
        }
        if (snapshot.Result == ChessGameResult.Draw)
        {
            DrawBow();
            return;
        }
        Finish(snapshot, 0.15f);
    }

    private void Finish(ChessSnapshot snapshot, float delay)
    {
        ChessSide loser = snapshot.Result == ChessGameResult.WhiteWins ? ChessSide.Black : ChessSide.White;
        ChessSide winner = ChessPosition.Opponent(loser);
        if (!_bySquare.TryGetValue(_board.KingSquare(loser), out PieceView? king) || king is null)
            return;
        Vector3 center = king.Position;
        FallKing(king, delay);
        foreach (PieceView piece in _pieces.ToArray())
        {
            if (Pieces.Side(piece.Piece) != winner || !piece.OnBoard)
                continue;
            float wave = Vector3.Distance(piece.Position, center) * 0.12f;
            int square = piece.Square;
            AddTween(piece, delay + 0.8f + wave, 0.9f, (p, t) =>
            {
                float hop = MathF.Abs(MathF.Sin(t * MathF.PI * 2f));
                p.Position = SquarePos(square) + Vector3.Up * (0.26f * hop);
                p.Yaw = MathF.Sin(t * MathF.PI * 2f) * 0.25f;
                float stretch = MathF.Sin(t * MathF.PI * 4f);
                p.Scale = new Vector3(1f - 0.06f * MathF.Abs(stretch), 1f + 0.1f * MathF.Abs(stretch), 1f - 0.06f * MathF.Abs(stretch));
            }, () =>
            {
                piece.Yaw = 0f;
                piece.Scale = Vector3.One;
                piece.Position = SquarePos(square);
            });
        }
        _director?.PlayFinish(center);
    }

    private void DrawBow()
    {
        foreach (ChessSide side in new[] { ChessSide.White, ChessSide.Black })
        {
            if (!_bySquare.TryGetValue(_board.KingSquare(side), out PieceView? king) || king is null)
                continue;
            float sign = side == ChessSide.White ? 1f : -1f;
            AddTween(king, 0.4f, 1.6f, (p, t) =>
            {
                float bow = MathF.Sin(MathF.PI * MathF.Min(t * 1.6f, 1f));
                p.Pitch = 0.22f * bow * sign;
                p.Scale = Vector3.One * (1f - 0.03f * bow);
            }, () =>
            {
                king.Pitch = 0f;
                king.Scale = Vector3.One;
            });
        }
        _director?.PlayFinish(Vector3.Up * 0.2f);
    }

    private void FallKing(PieceView king, float delay)
    {
        ChessSide side = Pieces.Side(king.Piece);
        Vector3 direction = (side == ChessSide.White ? new Vector3(0.42f, 0f, 0.91f) : new Vector3(-0.42f, 0f, -0.91f)).Normalized;
        Vector3 axis = new(direction.Z, 0f, -direction.X);
        float radius = king.Radius;
        float rest = MathF.PI - MathF.Atan2(king.Height, radius) + 0.05f;
        Vector3 pivot = SquarePos(king.Square) + direction * radius;
        Vector3 lean = direction * -radius;
        ClearTweens(king);
        king.Locked = true;
        bool struck = false;
        AddTween(king, delay, 1.2f, (p, t) =>
        {
            float angle;
            if (t < 0.5f)
                angle = rest * (t * 2f) * (t * 2f);
            else
            {
                float u = (t - 0.5f) * 2f;
                angle = rest - MathF.Sin(u * MathF.PI) * 0.16f * (1f - u * 0.6f);
                if (!struck)
                {
                    struck = true;
                    Impact(pivot, 1.1f);
                    Emit(_dust, pivot + Vector3.Up * 0.03f, 30, 1f);
                    Emit(_dust, pivot + direction * (king.Height * 0.75f) + Vector3.Up * 0.03f, 20, 0.8f);
                }
            }
            Quaternion rotation = Quaternion.FromAxisAngle(axis, angle);
            p.Orientation = rotation;
            p.Position = pivot + rotation.Rotate(lean);
            p.Scale = Vector3.One;
        }, () =>
        {
            Quaternion rotation = Quaternion.FromAxisAngle(axis, rest);
            king.Orientation = rotation;
            king.Position = pivot + rotation.Rotate(lean);
            king.Scale = Vector3.One;
            king.Locked = true;
        });
    }

    private void Promote(PieceView pawn, ChessSide side, ChessPieceType type, Vector3 square)
    {
        ClearTweens(pawn);
        int squareIndex = pawn.Square;
        _pieces.Remove(pawn);
        _bySquare.Remove(squareIndex);
        float pawnYaw = pawn.Yaw;
        AddTween(pawn, 0.08f, 0.3f, (p, t) =>
        {
            p.Scale = Vector3.One * MathF.Max(1f - Ease.InCubic(t), 0.01f);
            p.Yaw = pawnYaw + t * MathUtil.TwoPi * 2f;
            p.Position = square + Vector3.Up * (0.2f * t);
        }, pawn.Root.Destroy);
        PieceView promoted = CreatePiece(Pieces.Make(side, type));
        promoted.Square = squareIndex;
        promoted.OnBoard = true;
        promoted.Position = square;
        promoted.Scale = Vector3.One * 0.01f;
        _bySquare[squareIndex] = promoted;
        AddTween(promoted, 0.38f, 0.5f, (p, t) =>
        {
            p.Scale = Vector3.One * MathF.Max(Ease.OutBack(t), 0.01f);
            p.Yaw = MathUtil.TwoPi * (1f - t) * 1.5f;
            p.Position = square + Vector3.Up * (0.25f * (1f - t));
        }, () =>
        {
            promoted.Yaw = 0f;
            promoted.Scale = Vector3.One;
            promoted.Position = square;
            Impact(square, 0.5f);
        });
        Pillar(square);
        Flash(square + Vector3.Up * 0.6f, new Vector3(1f, 0.85f, 0.5f), 2.2f, 1.0f);
        for (int i = 0; i < 3; i++)
            Emit(_sparks, square + Vector3.Up * 0.3f, 40);
        _director?.PlayPromotion(square);
    }

    private void Land(PieceView piece, float strength)
    {
        Vector3 position = piece.Position;
        float amount = 0.12f + strength * 0.16f;
        AddTween(piece, 0f, 0.24f, (p, t) =>
        {
            float k = 1f - Ease.OutBack(t);
            p.Scale = new Vector3(1f + amount * 0.7f * k, 1f - amount * k, 1f + amount * 0.7f * k);
            p.Position = new Vector3(position.X, position.Y * (1f - Ease.OutCubic(t)), position.Z);
        }, () =>
        {
            piece.Scale = Vector3.One;
            piece.Position = SquarePos(piece.Square);
            piece.Pitch = 0f;
            piece.Roll = 0f;
        });
        if (strength > 0.3f)
            Emit(_dust, new Vector3(position.X, 0.03f, position.Z), 8 + (int)(strength * 14), 0.6f + strength * 0.5f);
    }

    private void LaunchVictim(PieceView victim, Vector3 from, Vector3 to, float delay, Action? impact = null)
    {
        ClearTweens(victim);
        victim.OnBoard = false;
        victim.Square = -1;
        ChessSide side = Pieces.Side(victim.Piece);
        Vector3 start = victim.Position;
        Vector3 push = to - from;
        push = push.WithY(0f);
        push = push.LengthSquared > 0.0001f ? push.Normalized : Vector3.UnitZ;
        int index = _captured[(int)side]++;
        int row = index / 4;
        int column = index % 4;
        float zSign = side == ChessSide.White ? 1f : -1f;
        GameObject? floor = Scene.Find("Floor");
        float trayY = 0f;
        if (floor is not null)
        {
            Vector3 floorTop = Vector3.TransformPoint(new Vector3(0f, 0.5f, 0f), floor.Transform.WorldMatrix);
            trayY = Vector3.TransformPoint(floorTop, _piecesRoot!.Transform.WorldMatrix.Invert()).Y;
        }
        Vector3 tray = new(2.62f + row * 0.44f, trayY, zSign * (1.7f - column * 0.44f));
        Vector3 control = Vector3.Lerp(start, tray, 0.45f) + Vector3.Up * (1.2f + Random.Shared.NextSingle() * 0.5f) + push * 0.3f;
        float yaw = victim.Yaw;
        float spin = (Random.Shared.NextSingle() > 0.5f ? 1f : -1f) * MathUtil.TwoPi * 2f;
        const float tumble = 2.2f;
        float finalYaw = -MathF.PI * 0.5f * zSign;
        bool struck = false;
        AddTween(victim, delay, 1.05f, (p, t) =>
        {
            if (!struck)
            {
                struck = true;
                impact?.Invoke();
            }
            float u = Ease.OutCubic(t);
            float v = 1f - u;
            p.Position = start * (v * v) + control * (2f * v * u) + tray * (u * u);
            if (t < 0.75f)
            {
                p.Pitch = tumble * Ease.OutCubic(t / 0.75f);
                p.Yaw = yaw + spin * Ease.OutCubic(t / 0.75f);
            }
            else
            {
                float settle = Ease.InOutCubic((t - 0.75f) / 0.25f);
                p.Pitch = tumble * (1f - settle);
                p.Yaw = yaw + spin + (finalYaw - (yaw + spin)) * settle;
            }
            p.Scale = Vector3.One * MathUtil.Lerp(1f, 0.78f, u);
        }, () =>
        {
            victim.Position = tray;
            victim.Pitch = 0f;
            victim.Roll = 0f;
            victim.Yaw = finalYaw;
            victim.Scale = Vector3.One * 0.78f;
            Emit(_dust, tray + Vector3.Up * 0.03f, 10);
        });
    }

    private static float TimeAtFraction(Func<float, float> easing, float fraction)
    {
        float previous = 0f;
        float before = easing(0f);
        for (int i = 1; i <= 32; i++)
        {
            float t = i / 32f;
            float value = easing(t);
            if (value >= fraction)
                return value > before ? previous + (t - previous) * ((fraction - before) / (value - before)) : t;
            previous = t;
            before = value;
        }
        return 1f;
    }

    private void CaptureImpact(Vector3 position, float strength)
    {
        Impact(position, strength + 0.5f, false);
        Flash(position + Vector3.Up * 0.35f, new Vector3(1f, 0.72f, 0.35f), 1.8f * strength, 0.45f);
        for (int i = 0; i < 3; i++)
            Emit(_sparks, position + Vector3.Up * 0.25f, 36);
        Emit(_dust, position + Vector3.Up * 0.05f, 30);
    }

    private void Impact(Vector3 position, float strength, bool shake = true)
    {
        if (shake)
            _director?.Impact(strength);
        if (strength > 0.25f)
            Flash(position + Vector3.Up * 0.25f, new Vector3(1f, 0.95f, 0.85f), 0.9f * strength, 0.25f);
    }

    private void Flash(Vector3 position, Vector3 color, float intensity, float duration)
    {
        Engine.Scene.Light? best = null;
        foreach (Engine.Scene.Light light in _flashes)
            if (best is null || light.Intensity < best.Intensity)
                best = light;
        if (best is null)
            return;
        float peak = intensity * EffectScale * Unit * Unit;
        best.Owner.Transform.Position = position * Unit;
        best.Color = color;
        best.Intensity = peak;
        _flashDecay[_flashes.IndexOf(best)] = peak / MathF.Max(duration, 0.05f);
    }

    private void Emit(List<ParticleSystem> pool, Vector3 position, int count, float speed = 1f)
    {
        if (pool.Count == 0)
            return;
        int index = ReferenceEquals(pool, _sparks) ? _sparkIndex++ : _dustIndex++;
        ParticleSystem system = pool[index % pool.Count];
        system.Transform.Position = position * Unit;
        system.Emit(Math.Max(1, (int)(count * EffectScale)));
    }

    private void Pillar(Vector3 square)
    {
        GameObject pillar = CreateRoot("Pillar", _effectsRoot);
        MeshRenderer renderer = pillar.AddComponent<MeshRenderer>();
        renderer.ResourceKey = "unit_box";
        renderer.MaterialAsset = new AssetReference($"{MaterialFolder}/MarkerPromote.mat");
        Vector3 position = (square + Vector3.Up * 1.1f) * Unit;
        _effects.Add(new EffectTween
        {
            Object = pillar,
            Duration = 0.9f,
            Apply = (obj, t) =>
            {
                float fade = 1f - Ease.InCubic(t);
                obj.Transform.Position = position + Vector3.Up * (t * 0.8f * Unit);
                obj.Transform.LocalScale = new Vector3((0.46f * fade + 0.03f) * Unit, 2.2f * (1f - t * 0.6f) * Unit, (0.46f * fade + 0.03f) * Unit);
            }
        });
    }

    private void UpdateMarkers()
    {
        bool ready = _built && _game is not null;
        _selectMarker.Active = ready && _selected >= 0;
        if (_selectMarker.Active)
        {
            _selectMarker.Transform.LocalPosition = SquarePos(_selected) + Vector3.Up * 0.004f;
            _selectMarker.Transform.LocalScale = new Vector3(DesignSquare, 0.012f, DesignSquare);
        }
        ChessMove last = ready ? _game!.Snapshot.LastMove : ChessMove.None;
        for (int i = 0; i < 2; i++)
        {
            int square = i == 0 ? last.From : last.To;
            bool show = ready && last.IsValid && square < 64 && !_tweens.Exists(t => t.Piece.Square == square);
            _lastMarkers[i].Active = show;
            if (show)
                _lastMarkers[i].Transform.LocalPosition = SquarePos(square) + Vector3.Up * 0.003f;
        }
        bool check = ready && !_game!.Snapshot.IsOver && _board.Moves.Count > 0 && _board.InCheck(_board.Turn);
        _checkMarker.Active = check;
        if (check)
        {
            _checkMarker.Transform.LocalPosition = SquarePos(_board.KingSquare(_board.Turn)) + Vector3.Up * 0.005f;
            _checkMarker.Transform.LocalScale = new Vector3(DesignSquare, 0.012f, DesignSquare);
        }
        Span<ChessMove> moves = stackalloc ChessMove[MaxMarkers];
        int count = ready && _selected >= 0 ? MovesFrom(_selected, moves) : 0;
        for (int i = 0; i < MaxMarkers; i++)
        {
            GameObject marker = _targetMarkers[i];
            bool show = i < count;
            marker.Active = show;
            if (!show)
                continue;
            int to = moves[i].To;
            byte mover = _board.Board[_selected];
            bool capture = _board.Board[to] != 0 || (to == _board.EnPassant && (mover & 7) == (byte)ChessPieceType.Pawn);
            float size = capture ? DesignSquare : _hover == to ? 0.26f : 0.17f;
            marker.Transform.LocalPosition = SquarePos(to) + Vector3.Up * (capture ? 0.0045f : 0.006f);
            marker.Transform.LocalScale = new Vector3(size, 0.012f, size);
            marker.GetComponent<MeshRenderer>()!.MaterialAsset = capture ? _markerCapture : _markerMove;
        }
    }

    private int MovesFrom(int from, Span<ChessMove> buffer)
    {
        int count = 0;
        Span<ChessMove> all = stackalloc ChessMove[256];
        int total = _board.GenerateMoves(all);
        for (int i = 0; i < total && count < buffer.Length; i++)
        {
            if (all[i].From != from)
                continue;
            bool duplicate = false;
            for (int j = 0; j < count; j++)
                if (buffer[j].To == all[i].To)
                    duplicate = true;
            if (!duplicate)
                buffer[count++] = all[i];
        }
        return count;
    }

    private bool IsTarget(int square)
    {
        if (_selected < 0)
            return false;
        Span<ChessMove> moves = stackalloc ChessMove[MaxMarkers];
        int count = MovesFrom(_selected, moves);
        for (int i = 0; i < count; i++)
            if (moves[i].To == square)
                return true;
        return false;
    }

    private bool BuildRay(out Vector3 origin, out Vector3 direction)
    {
        origin = Vector3.Zero;
        direction = Vector3.Forward;
        if (_camera is null || !Input.HasWindow)
            return false;
        if (!ChessViewport.TryGetPointer(out float ndcX, out float ndcY, out float aspect))
            return false;
        Quaternion rotation = _camera.Owner.Transform.Rotation;
        Vector3 forward = rotation.Rotate(Vector3.Forward);
        Vector3 right = rotation.Rotate(Vector3.Right);
        Vector3 up = rotation.Rotate(Vector3.Up);
        float tanY = MathF.Tan(_camera.FieldOfViewY * 0.5f);
        float tanX = tanY * aspect;
        origin = _camera.Owner.Transform.Position * (1f / Unit);
        direction = (forward + right * (ndcX * tanX) + up * (ndcY * tanY)).Normalized;
        return true;
    }

    private int PickSquare(Vector3 origin, Vector3 direction)
    {
        int bestSquare = -1;
        float bestT = float.MaxValue;
        foreach (KeyValuePair<int, PieceView> entry in _bySquare)
        {
            PieceView piece = entry.Value;
            if (!piece.OnBoard || (_dragging && entry.Key == _selected))
                continue;
            if (!RayCylinder(origin, direction, piece.Position, piece.Radius * 1.15f, piece.Height, out float t) || t <= 0f || t >= bestT)
                continue;
            bestT = t;
            bestSquare = entry.Key;
        }
        if (bestSquare >= 0)
            return bestSquare;
        if (MathF.Abs(direction.Y) < 0.0001f)
            return -1;
        float distance = -origin.Y / direction.Y;
        if (distance <= 0f)
            return -1;
        Vector3 point = origin + direction * distance;
        int file = (int)MathF.Round(3.5f - point.X / DesignSquare);
        int rank = (int)MathF.Round(point.Z / DesignSquare + 3.5f);
        return file is >= 0 and < 8 && rank is >= 0 and < 8 ? Squares.Of(file, rank) : -1;
    }

    private static bool RayCylinder(Vector3 origin, Vector3 direction, Vector3 basePosition, float radius, float height, out float t)
    {
        t = 0f;
        Vector3 w = origin - basePosition;
        float b = direction.Y;
        float d = Vector3.Dot(direction, w);
        float e = w.Y;
        float denominator = 1f - b * b;
        float t0 = MathF.Abs(denominator) < 0.0001f ? -d : (b * e - d) / denominator;
        float s = MathUtil.Clamp(e + b * t0, 0f, height);
        Vector3 center = basePosition + Vector3.Up * s;
        t = Vector3.Dot(direction, center - origin);
        if (t <= 0f)
            return false;
        return Vector3.DistanceSquared(origin + direction * t, center) <= radius * radius;
    }

    private void UpdateInput(float dt)
    {
        if (!_built || _game is null)
            return;
        if (_floatPiece is not null && !_floatPiece.Busy && Time.TotalTime > _floatUntil)
        {
            _floatPiece.Position = SquarePos(_floatPiece.Square);
            _floatPiece.Scale = Vector3.One;
            _floatPiece.Pitch = 0f;
            _floatPiece.Roll = 0f;
            _floatPiece = null;
        }
        bool hasRay = BuildRay(out Vector3 origin, out Vector3 direction);
        bool pointer = Input.HasWindow && Input.IsMouseInsideWindow && Screen.IsFocused;
        bool interactive = pointer && !ChessHud.PointerOverBar && !(_director?.IsCinematic ?? false);
        int hover = interactive && hasRay ? PickSquare(origin, direction) : -1;
        if (hover != _hover)
            _hover = hover;
        bool canPlay = _game.CanInteract;
        ChessSide side = _game.LocalSide;
        if (interactive && Input.IsMousePressed(MouseButton.Left))
        {
            byte hovered = hover >= 0 ? _board.Board[hover] : (byte)0;
            if (canPlay && hover >= 0 && hovered != 0 && Pieces.Is(hovered, side) && _bySquare.TryGetValue(hover, out PieceView? candidate) && candidate is { Busy: false })
            {
                Select(hover);
                _dragging = true;
                _dragVelocity = Vector3.Zero;
                _lastDragPosition = candidate.Position;
            }
            else if (canPlay && _selected >= 0 && hover >= 0 && IsTarget(hover))
            {
                Commit(hover);
            }
            else if (hover != _selected)
            {
                Deselect();
            }
        }
        if (_dragging)
        {
            if (Input.IsMouseDown(MouseButton.Left) && _selected >= 0 && _bySquare.TryGetValue(_selected, out PieceView? dragged) && dragged is not null)
            {
                if (hasRay && MathF.Abs(direction.Y) > 0.0001f)
                {
                    float distance = (0.3f - origin.Y) / direction.Y;
                    if (distance > 0f)
                    {
                        float limit = SquareSize * 4.4f;
                        Vector3 point = new(MathUtil.Clamp((origin + direction * distance).X, -limit, limit), 0.3f, MathUtil.Clamp((origin + direction * distance).Z, -limit, limit));
                        _dragVelocity = (point - _lastDragPosition) / MathF.Max(dt, 0.0001f);
                        _lastDragPosition = point;
                        dragged.Position = point;
                        dragged.Pitch = MathUtil.Clamp(-_dragVelocity.Z * 0.04f, -0.2f, 0.2f);
                        dragged.Roll = MathUtil.Clamp(_dragVelocity.X * 0.04f, -0.2f, 0.2f);
                        dragged.Scale = Vector3.One * 1.08f;
                    }
                }
            }
            else
            {
                if (canPlay && hover >= 0 && hover != _selected && IsTarget(hover))
                {
                    Commit(hover);
                }
                else
                {
                    if (_selected >= 0 && _bySquare.TryGetValue(_selected, out PieceView? dropped) && dropped is not null)
                    {
                        Vector3 air = dropped.Position;
                        Vector3 home = SquarePos(_selected);
                        AddTween(dropped, 0f, 0.16f, (p, t) =>
                        {
                            p.Position = Vector3.Lerp(air, home + Vector3.Up * 0.05f, Ease.OutCubic(t));
                            p.Pitch *= 1f - t;
                            p.Roll *= 1f - t;
                            p.Scale = Vector3.One * MathUtil.Lerp(1.08f, 1.04f, t);
                        }, () => Land(dropped, 0.1f));
                    }
                    _dragging = false;
                }
            }
        }
        if (interactive && !_dragging && Input.IsMousePressed(MouseButton.Right) && Input.MouseDelta.LengthSquared < 4f)
            Deselect();
        UpdateIdle(dt);
    }

    private void Select(int square)
    {
        if (_selected >= 0 && _selected != square && _bySquare.TryGetValue(_selected, out PieceView? previous) && previous is { Busy: false })
        {
            previous.Scale = Vector3.One;
            previous.Position = SquarePos(_selected);
            previous.Pitch = 0f;
            previous.Roll = 0f;
        }
        _selected = square;
        if (_bySquare.TryGetValue(square, out PieceView? piece) && piece is not null)
            Flash(piece.Position + Vector3.Up * 0.2f, new Vector3(0.4f, 0.6f, 1f), 0.8f, 0.35f);
    }

    private void Deselect()
    {
        if (_selected >= 0 && !_dragging && _bySquare.TryGetValue(_selected, out PieceView? piece) && piece is { Busy: false })
        {
            piece.Scale = Vector3.One;
            piece.Position = SquarePos(_selected);
            piece.Pitch = 0f;
            piece.Roll = 0f;
        }
        _selected = -1;
        _dragging = false;
    }

    private void Commit(int to)
    {
        int from = _selected;
        _dragging = false;
        if (from >= 0 && _game!.CanInteract && _game.TryMove((byte)from, (byte)to, PromotionPiece()))
        {
            _selected = -1;
            if (_bySquare.TryGetValue(from, out PieceView? piece) && piece is { Busy: false })
            {
                _floatPiece = piece;
                _floatUntil = Time.TotalTime + 0.75f;
            }
            return;
        }
        Deselect();
    }

    private static byte PromotionPiece()
    {
        if (Input.IsKeyDown(KeyCode.LeftShift) || Input.IsKeyDown(KeyCode.RightShift))
            return (byte)ChessPieceType.Knight;
        if (Input.IsKeyDown(KeyCode.LeftControl) || Input.IsKeyDown(KeyCode.RightControl))
            return (byte)ChessPieceType.Rook;
        if (Input.IsKeyDown(KeyCode.LeftAlt) || Input.IsKeyDown(KeyCode.RightAlt))
            return (byte)ChessPieceType.Bishop;
        return (byte)ChessPieceType.Queen;
    }

    private void UpdateIdle(float dt)
    {
        float time = Time.TotalTime;
        foreach (KeyValuePair<int, PieceView> entry in _bySquare)
        {
            PieceView piece = entry.Value;
            if (!piece.OnBoard || piece.Busy || piece.Locked || ReferenceEquals(piece, _floatPiece))
                continue;
            bool selected = entry.Key == _selected;
            bool hover = entry.Key == _hover && _game!.CanInteract && Pieces.Is(piece.Piece, _game.LocalSide) && _selected < 0;
            float target = hover ? 1f : 0f;
            piece.Hover += (target - piece.Hover) * (1f - MathF.Exp(-dt * 16f));
            if (MathF.Abs(piece.Hover - target) < 0.003f)
                piece.Hover = target;
            float lift = selected ? 0.055f + MathF.Sin(time * 4.2f) * 0.014f : 0.022f * piece.Hover;
            float scale = selected ? 1.045f + MathF.Sin(time * 4.2f) * 0.008f : 1f + 0.035f * piece.Hover;
            piece.Position = SquarePos(entry.Key) + Vector3.Up * lift;
            piece.Scale = Vector3.One * scale;
            piece.Pitch = 0f;
            piece.Roll = 0f;
            piece.Yaw = 0f;
        }
    }
}

public static class Ease
{
    public static float InCubic(float t) => t * t * t;
    public static float OutCubic(float t) => 1f - (1f - t) * (1f - t) * (1f - t);
    public static float InOutCubic(float t) => t < 0.5f ? 4f * t * t * t : 1f - MathF.Pow(-2f * t + 2f, 3f) / 2f;
    public static float InOutSine(float t) => -(MathF.Cos(MathF.PI * t) - 1f) / 2f;
    public static float OutQuint(float t) => 1f - MathF.Pow(1f - t, 5f);
    public static float OutBack(float t)
    {
        const float c1 = 1.70158f;
        const float c3 = c1 + 1f;
        return 1f + c3 * MathF.Pow(t - 1f, 3f) + c1 * MathF.Pow(t - 1f, 2f);
    }
}

internal static class ChessViewport
{
    public static bool TryGetViewport(out float u, out float v)
    {
        u = 0f;
        v = 0f;
        Size2D window = Screen.WindowSize;
        if (window.Width <= 0 || window.Height <= 0)
            return false;
        Vector2 mouse = Input.MousePosition;
        float offsetX = 0f;
        float offsetY = 0f;
        float width = window.Width;
        float height = window.Height;
        if (Application.IsEditor && Screen.InputViewport is { } viewport)
        {
            Size2D frame = Screen.FramebufferSize;
            float kx = frame.Width > 0 ? (float)window.Width / frame.Width : 1f;
            float ky = frame.Height > 0 ? (float)window.Height / frame.Height : 1f;
            offsetX = viewport.Minimum.X * kx;
            offsetY = viewport.Minimum.Y * ky;
            width = viewport.Size.X * kx;
            height = viewport.Size.Y * ky;
        }
        if (width <= 0f || height <= 0f)
            return false;
        u = (mouse.X - offsetX) / width;
        v = (mouse.Y - offsetY) / height;
        return u >= 0f && u <= 1f && v >= 0f && v <= 1f;
    }

    public static bool TryGetPointer(out float x, out float y, out float aspect)
    {
        x = 0f;
        y = 0f;
        aspect = 1f;
        if (!TryGetViewport(out float u, out float v))
            return false;
        x = u * 2f - 1f;
        y = 1f - v * 2f;
        Size2D window = Screen.WindowSize;
        if (Application.IsEditor && Screen.InputViewport is { } viewport)
            aspect = viewport.Size.X / MathF.Max(viewport.Size.Y, 0.001f);
        else
            aspect = (float)window.Width / MathF.Max(window.Height, 1);
        return true;
    }
}
