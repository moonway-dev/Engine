using System.Threading;
using System.Threading.Tasks;
using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;

public sealed class ChessPlayer : ScriptBehaviour
{
}

internal static class SteamInvite
{
    private static string _address = string.Empty;
    private static int _port;

    public static bool Pending(SteamTransport steam)
    {
        if (steam.TryTakeInvite(out string address, out int port))
        {
            _address = address;
            _port = port;
        }
        return _address.Length > 0;
    }

    public static void Join(NetworkManager network, string gameScene)
    {
        if (_address.Length == 0)
            return;
        SteamTransport? steam = network.Transport.Resolve<SteamTransport>(network.Scene) ?? network.GetComponent<SteamTransport>();
        if (steam is null)
            return;
        network.Transport = new ComponentReference(steam.Id);
        steam.VirtualPort = _port;
        network.Address = _address;
        if (network.StartClientAndLoadScene(gameScene))
            _address = string.Empty;
    }
}

public sealed class ChessGame : ScriptBehaviour
{
    public GameObject? Board;
    public GameObject? Director;
    public string ScenePath = "Scenes/Chess.scene";

    [InspectorRange(1f, 6f)]
    public int ComputerDepth = 5;
    [InspectorRange(100f, 5000f)]
    public int ComputerTimeMs = 1200;
    [InspectorRange(0f, 5f)]
    public float ComputerDelay = 0.7f;

    private NetworkManager? _network;
    private NetworkIdentity? _identity;
    private NetworkIdentity? _localIdentity;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly ChessPosition _position = new();
    private ChessSnapshot _snapshot = new();
    private ReadOnlyMemory<byte> _lastState = ReadOnlyMemory<byte>.Empty;
    private ChessGameResult _result;
    private ChessEndReason _reason;
    private ChessFlags _flags;
    private byte _whitePlayer;
    private byte _blackPlayer;
    private bool _pendingMove;
    private float _pendingSince;
    private CancellationTokenSource? _cpuLifetime;
    private volatile bool _cpuDone;
    private ChessMove _cpuMove;
    private bool _cpuThinking;
    private float _cpuReadyAt;
    private float _resignPressed = -10f;
    private float _drawPressed = -10f;
    private bool _initialized;

    public int Version { get; private set; }
    public ChessSnapshot Snapshot => _snapshot;
    public bool IsNetworked => _network is { IsActiveInHierarchy: true, IsNetworked: true };
    public bool IsAuthority => !IsNetworked || _network!.IsServer;
    public bool IsComputerThinking => _cpuThinking;
    public float ComputerProgress { get; private set; }

    public ChessSide LocalSide
    {
        get
        {
            if (!IsNetworked)
                return ChessSide.White;
            return SideOf(_network!.LocalPlayerId);
        }
    }

    public bool IsLocalTurn => _snapshot is { IsOver: false } && _snapshot.Turn == LocalSide && LocalSide != ChessSide.None;

    public bool CanInteract => _initialized && IsLocalTurn && !_pendingMove && !_cpuThinking && !(_snapshot.Computer && _snapshot.Turn == ChessSide.Black);

    public bool IsWaitingForOpponent => IsNetworked && _network!.IsHost && !HasOpponent();
    public bool InLobby { get; private set; }
    public bool Started => !InLobby && _initialized;

    public NetworkManager? Network => _network;

    public override void OnStart()
    {
        _network = Scene.FindComponent<NetworkManager>();
        _identity = Owner.GetComponent<NetworkIdentity>();
        if (IsNetworked)
        {
            _network!.Enabled = true;
            _subscriptions.Add(_network.SubscribeInput<ChessMoveCommand>(OnMoveCommand));
            _subscriptions.Add(_network.SubscribeInput<ChessActionCommand>(OnActionCommand));
        }
        if (!IsAuthority)
            return;
        if (IsNetworked)
            StartNewGame(computer: false);
        else
            InLobby = true;
    }

    public override void OnUpdate()
    {
        if (!IsAuthority)
            ReadState();
        if (_pendingMove && Time.TotalTime - _pendingSince > 2f)
            _pendingMove = false;
        UpdateComputer();
        UpdateInvites();
        UpdateShortcuts();
    }

    public override void OnDisable()
    {
        foreach (IDisposable subscription in _subscriptions)
            subscription.Dispose();
        _subscriptions.Clear();
        _cpuLifetime?.Cancel();
        _cpuThinking = false;
        _cpuDone = false;
    }

    public override void OnDestroy() => OnDisable();

    private ChessSide SideOf(int playerId)
    {
        if (!IsNetworked)
            return playerId == 0 ? ChessSide.White : ChessSide.None;
        byte white = _whitePlayer != 0 ? _whitePlayer : (byte)1;
        byte black = _blackPlayer != 0 ? _blackPlayer : (byte)2;
        if (playerId == white)
            return ChessSide.White;
        if (playerId == black)
            return ChessSide.Black;
        return ChessSide.None;
    }

    private NetworkIdentity? LocalIdentity
    {
        get
        {
            if (_localIdentity is { Owner: not null } identity && identity.IsActiveInHierarchy)
                return identity;
            _localIdentity = null;
            foreach (NetworkIdentity candidate in Scene.FindComponents<NetworkIdentity>())
            {
                if (candidate.Owner.GetComponent<ChessPlayer>() is null)
                    continue;
                bool local = IsNetworked ? candidate.IsLocalPlayer : candidate.OwnerId == 0;
                if (!local)
                    continue;
                _localIdentity = candidate;
                break;
            }
            return _localIdentity;
        }
    }

    private bool HasOpponent()
    {
        foreach (NetworkIdentity candidate in Scene.FindComponents<NetworkIdentity>())
            if (candidate.OwnerId == _blackPlayer && _blackPlayer != 0 && candidate.Owner.GetComponent<ChessPlayer>() is not null)
                return true;
        return false;
    }

    private void StartNewGame(bool computer)
    {
        _position.Reset();
        _result = ChessGameResult.Ongoing;
        _reason = ChessEndReason.None;
        _flags = computer ? ChessFlags.ComputerOpponent : ChessFlags.None;
        if (IsNetworked)
        {
            _whitePlayer = 1;
            _blackPlayer = 2;
        }
        else
        {
            _whitePlayer = 0;
            _blackPlayer = 0;
        }
        _cpuLifetime?.Cancel();
        _cpuThinking = false;
        _cpuDone = false;
        _pendingMove = false;
        _cpuReadyAt = 0f;
        Publish();
    }

    private void Publish()
    {
        if (_identity is not null)
            _identity.SetPresentationState(ChessStateCodec.Encode(_result, _reason, _flags, _position.Turn, _whitePlayer, _blackPlayer, _position.Moves));
        ChessSnapshot snapshot = new()
        {
            Result = _result,
            Reason = _reason,
            Flags = _flags,
            Turn = _position.Turn,
            WhitePlayer = _whitePlayer,
            BlackPlayer = _blackPlayer
        };
        snapshot.Moves.AddRange(_position.Moves);
        Adopt(snapshot);
    }

    private void ReadState()
    {
        if (_identity is null)
            return;
        ReadOnlyMemory<byte> state = _identity.PresentationState;
        if (state.IsEmpty || state.Equals(_lastState))
            return;
        _lastState = state;
        if (ChessStateCodec.TryDecode(state.Span, out ChessSnapshot? decoded))
            Adopt(decoded);
    }

    private bool SameAs(ChessSnapshot other) =>
        other.Result == _snapshot.Result && other.Reason == _snapshot.Reason && other.Flags == _snapshot.Flags
        && other.Turn == _snapshot.Turn && other.WhitePlayer == _snapshot.WhitePlayer && other.BlackPlayer == _snapshot.BlackPlayer
        && other.Moves.Count == _snapshot.Moves.Count
        && (other.Moves.Count == 0 || other.Moves[^1] == _snapshot.Moves[^1]);

    private void Adopt(ChessSnapshot snapshot)
    {
        _initialized = true;
        _whitePlayer = snapshot.WhitePlayer;
        _blackPlayer = snapshot.BlackPlayer;
        if (SameAs(snapshot))
        {
            _snapshot = snapshot;
            return;
        }
        _snapshot = snapshot;
        _pendingMove = false;
        Version++;
        if (!IsAuthority)
            SyncReplica();
    }

    private void SyncReplica()
    {
        List<ChessMove> moves = _snapshot.Moves;
        List<ChessMove> mine = _position.Moves;
        int common = 0;
        while (common < moves.Count && common < mine.Count && moves[common] == mine[common])
            common++;
        if (common == 0)
            _position.Reset();
        for (int i = common; i < moves.Count; i++)
        {
            if (!_position.TryMake(moves[i], out _))
                break;
        }
    }

    private void OnMoveCommand(NetworkIdentity identity, ChessMoveCommand command)
    {
        if (IsAuthority)
            ApplyMove(SideOf(identity.OwnerId), new ChessMove(command.From, command.To, command.Promotion));
    }

    private void ApplyMove(ChessSide side, ChessMove move)
    {
        if (side == ChessSide.None || side != _position.Turn || _result != ChessGameResult.Ongoing)
            return;
        if (!_position.TryMake(move, out ChessMove normalized))
            return;
        _flags &= ~(ChessFlags.WhiteDrawOffer | ChessFlags.BlackDrawOffer);
        _result = _position.GetResult(out _reason);
        if ((_flags & ChessFlags.ComputerOpponent) != 0 && _position.Turn == ChessSide.Black)
            _cpuReadyAt = Time.TotalTime + ComputerDelay;
        Publish();
    }

    private void OnActionCommand(NetworkIdentity identity, ChessActionCommand command)
    {
        if (IsAuthority)
            ApplyAction(SideOf(identity.OwnerId), command.Kind);
    }

    private void ApplyAction(ChessSide side, byte kind)
    {
        if (side == ChessSide.None)
            return;
        ChessFlags offer = side == ChessSide.White ? ChessFlags.WhiteDrawOffer : ChessFlags.BlackDrawOffer;
        ChessFlags otherOffer = side == ChessSide.White ? ChessFlags.BlackDrawOffer : ChessFlags.WhiteDrawOffer;
        ChessFlags rematch = side == ChessSide.White ? ChessFlags.WhiteRematch : ChessFlags.BlackRematch;
        ChessFlags otherRematch = side == ChessSide.White ? ChessFlags.BlackRematch : ChessFlags.WhiteRematch;
        switch (kind)
        {
            case ChessSnapshot.ActionResign:
                if (_result != ChessGameResult.Ongoing)
                    return;
                _result = side == ChessSide.White ? ChessGameResult.BlackWins : ChessGameResult.WhiteWins;
                _reason = ChessEndReason.Resignation;
                break;
            case ChessSnapshot.ActionDrawOffer:
                if (_result != ChessGameResult.Ongoing)
                    return;
                if ((_flags & otherOffer) != 0)
                {
                    _result = ChessGameResult.Draw;
                    _reason = ChessEndReason.DrawAgreement;
                }
                else
                {
                    _flags |= offer;
                }
                break;
            case ChessSnapshot.ActionDrawAccept:
                if (_result != ChessGameResult.Ongoing || (_flags & otherOffer) == 0)
                    return;
                _result = ChessGameResult.Draw;
                _reason = ChessEndReason.DrawAgreement;
                break;
            case ChessSnapshot.ActionDrawDecline:
                _flags &= ~otherOffer;
                break;
            case ChessSnapshot.ActionRematch:
                if (_result == ChessGameResult.Ongoing)
                    return;
                if ((_flags & ChessFlags.ComputerOpponent) != 0 || (_flags & otherRematch) != 0)
                {
                    StartNewGame(computer: (_flags & ChessFlags.ComputerOpponent) != 0);
                    return;
                }
                _flags |= rematch;
                break;
            default:
                return;
        }
        Publish();
    }

    public bool TryMove(byte from, byte to, byte promotion)
    {
        if (!CanInteract)
            return false;
        if (!_position.TryNormalize(new ChessMove(from, to, promotion), out ChessMove normalized))
            return false;
        if (IsNetworked)
        {
            if (LocalIdentity is not { } identity)
                return false;
            _pendingMove = _network!.SendCommand(identity, new ChessMoveCommand(normalized.From, normalized.To, normalized.Promotion));
            _pendingSince = Time.TotalTime;
            return _pendingMove;
        }
        _pendingMove = true;
        ApplyMove(ChessSide.White, normalized);
        return true;
    }

    public bool IsLegalTarget(byte from, byte to, out byte promotionRequired)
    {
        promotionRequired = 0;
        if (!_position.TryNormalize(new ChessMove(from, to, 5), out ChessMove normalized))
            return false;
        promotionRequired = normalized.Promotion != 0 ? normalized.Promotion : (byte)0;
        return true;
    }

    private void SendAction(byte kind)
    {
        ChessSide side = LocalSide;
        if (side == ChessSide.None || !_initialized)
            return;
        bool over = _snapshot.IsOver;
        if (kind == ChessSnapshot.ActionRematch ? !over : over)
            return;
        if (IsNetworked)
        {
            if (LocalIdentity is { } identity)
                _network!.SendCommand(identity, new ChessActionCommand(kind));
            return;
        }
        ApplyAction(side, kind);
    }

    public void Resign() => SendAction(ChessSnapshot.ActionResign);
    public void OfferDraw() => SendAction(ChessSnapshot.ActionDrawOffer);
    public void AcceptDraw() => SendAction(ChessSnapshot.ActionDrawAccept);
    public void DeclineDraw() => SendAction(ChessSnapshot.ActionDrawDecline);
    public void RequestRematch() => SendAction(ChessSnapshot.ActionRematch);

    public void StartOffline()
    {
        if (IsNetworked || !InLobby)
            return;
        InLobby = false;
        StartNewGame(computer: true);
    }

    public bool HostOnline() => !IsNetworked && InLobby && _network is { } host && host.StartHostAndLoadScene(ScenePath);

    public bool JoinOnline() => !IsNetworked && InLobby && _network is { } guest && guest.StartClientAndLoadScene(ScenePath);

    public void ToggleDraw()
    {
        if (_snapshot.IsOver || LocalSide == ChessSide.None || !Started)
            return;
        if (_snapshot.DrawOfferedTo(LocalSide))
            AcceptDraw();
        else
            OfferDraw();
    }

    public bool Invite()
    {
        if (!IsNetworked || _network is not { IsHost: true } network)
            return false;
        SteamTransport? steam = network.Transport.Resolve<SteamTransport>(network.Scene) ?? network.GetComponent<SteamTransport>();
        return steam?.OpenInviteOverlay() ?? false;
    }

    public void HandleDrawKey()
    {
        if (_snapshot.IsOver || LocalSide == ChessSide.None)
            return;
        if (_snapshot.DrawOfferedTo(LocalSide))
        {
            AcceptDraw();
            _drawPressed = -10f;
            return;
        }
        if (Time.TotalTime - _drawPressed < 2f)
        {
            OfferDraw();
            _drawPressed = -10f;
        }
        else
        {
            _drawPressed = Time.TotalTime;
        }
    }

    public void HandleResignKey()
    {
        if (_snapshot.IsOver || LocalSide == ChessSide.None)
            return;
        if (Time.TotalTime - _resignPressed < 2f)
        {
            Resign();
            _resignPressed = -10f;
        }
        else
        {
            _resignPressed = Time.TotalTime;
        }
    }

    private void UpdateShortcuts()
    {
        if (!_initialized)
            return;
        if (Input.IsKeyPressed(KeyCode.R))
            HandleResignKey();
        if (Input.IsKeyPressed(KeyCode.D))
            HandleDrawKey();
        if (Input.IsKeyPressed(KeyCode.Enter) || Input.IsKeyPressed(KeyCode.N) || Input.IsKeyPressed(KeyCode.KeyPadEnter))
            RequestRematch();
        if (Input.IsKeyPressed(KeyCode.I))
            Invite();
    }

    private void UpdateInvites()
    {
        if (_network is null || !_network.IsActiveInHierarchy)
            return;
        if (_network.IsClientOnly)
            return;
        if (_network.IsHost && HasOpponent())
            return;
        SteamTransport? steam = _network.Transport.Resolve<SteamTransport>(_network.Scene) ?? _network.GetComponent<SteamTransport>();
        if (steam is null || !SteamInvite.Pending(steam))
            return;
        SteamInvite.Join(_network, ScenePath);
    }

    private void UpdateComputer()
    {
        if (!IsAuthority || _snapshot is { Computer: false } || _snapshot.IsOver)
        {
            ComputerProgress = 0f;
            return;
        }
        float since = Time.TotalTime - _cpuReadyAt;
        ComputerProgress = _cpuThinking ? Math.Clamp(since / MathF.Max(ComputerTimeMs / 1000f, 0.1f), 0f, 1f) : 0f;
        if (_snapshot.Turn != ChessSide.Black)
        {
            if (_cpuThinking && !_cpuDone)
            {
                _cpuLifetime?.Cancel();
                _cpuThinking = false;
            }
            return;
        }
        if (_cpuDone)
        {
            _cpuDone = false;
            _cpuThinking = false;
            ChessMove move = _cpuMove.IsValid ? _cpuMove : FirstLegalMove();
            if (move.IsValid)
                ApplyMove(ChessSide.Black, move);
            return;
        }
        if (_cpuThinking || since < 0f)
            return;
        if (Board?.GetComponent<ChessBoardView>() is { IsAnimating: true })
            return;
        ScheduleComputer();
    }

    private ChessMove FirstLegalMove()
    {
        Span<ChessMove> moves = stackalloc ChessMove[256];
        int count = _position.GenerateMoves(moves);
        return count > 0 ? moves[Random.Shared.Next(count)] : ChessMove.None;
    }

    private void ScheduleComputer()
    {
        _cpuThinking = true;
        ChessPosition position = _position.Clone();
        int depth = ComputerDepth;
        int time = ComputerTimeMs;
        int seed = Random.Shared.Next();
        CancellationTokenSource lifetime = _cpuLifetime = new();
        Task.Run(() =>
        {
            ChessMove move = ChessMove.None;
            try
            {
                move = ChessSearch.Find(position, depth, time, seed, lifetime.Token);
            }
            catch (Exception)
            {
                move = ChessMove.None;
            }
            _cpuMove = move;
            _cpuDone = true;
        });
    }
}
