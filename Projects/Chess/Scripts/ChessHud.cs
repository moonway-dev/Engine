using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;

public sealed class ChessHud : ScriptBehaviour
{
    public GameObject? Game;

    private const float ButtonHeight = 46f;
    private const float Spacing = 10f;
    private const float BottomMargin = 18f;
    private static readonly string[] LobbyButtons = ["BtnComputer", "BtnHost", "BtnJoin"];
    private static readonly float[] LobbyWidths = [250f, 250f, 250f];
    private static readonly string[] MatchButtons = ["BtnRematch", "BtnResign", "BtnDraw", "BtnInvite"];
    private static readonly float[] MatchWidths = [190f, 150f, 250f, 230f];

    private UIDocument? _document;
    private ChessGame? _game;
    private ChessBoardView? _board;
    private bool _down;
    private string _hovered = string.Empty;

    public static bool PointerOverBar { get; private set; }

    public override void OnStart()
    {
        _document = Owner.GetComponent<UIDocument>();
        _game = Game?.GetComponent<ChessGame>();
        _board = Scene.FindComponent<ChessBoardView>();
    }

    public override void OnUpdate()
    {
        if (_document is not { } document || _game is null)
            return;
        if (document.GetActualWidth("HudRoot") is not float width || document.GetActualHeight("HudRoot") is not float height || width <= 1f || height <= 1f)
            return;
        ChessSnapshot snapshot = _game.Snapshot;
        ChessSide side = _game.LocalSide;
        bool lobby = _game.InLobby;
        bool started = _game.Started;
        bool over = started && snapshot.IsOver;
        document.SetVisible("LobbyBar", lobby);
        document.SetVisible("MatchBar", started);
        document.SetVisible("BtnRematch", over);
        document.SetVisible("BtnResign", !over);
        document.SetVisible("BtnDraw", !over);
        document.SetVisible("BtnInvite", !over && _game.IsNetworked && _game.Network is { IsHost: true });
        document.SetText("BtnDrawText", snapshot.DrawOfferedTo(side) ? "Accept Draw" : "Offer Draw");
        document.SetText("BtnRematchText", started && snapshot.RematchRequested(ChessPosition.Opponent(side)) ? "Accept Rematch" : "Rematch");
        document.SetText("Status", StatusText(_game, _board, snapshot, lobby, started, over, side));

        bool active = Input.HasWindow && Input.IsMouseInsideWindow && Screen.IsFocused;
        bool has = ChessViewport.TryGetViewport(out float u, out float v) && active;
        float x = u * width;
        float y = v * height;
        int hit = -1;
        string hovered = string.Empty;
        if (has && y >= height - BottomMargin - ButtonHeight && y <= height - BottomMargin)
        {
            if (lobby)
                hit = Hit(document, LobbyButtons, LobbyWidths, width, x);
            else if (started)
                hit = Hit(document, MatchButtons, MatchWidths, width, x);
            if (hit >= 0)
                hovered = lobby ? LobbyButtons[hit] : MatchButtons[hit];
        }
        PointerOverBar = hovered.Length > 0;
        if (hovered != _hovered)
        {
            if (_hovered.Length > 0)
                document.SetOpacity(_hovered, 1f);
            _hovered = hovered;
        }
        if (hovered.Length > 0)
            document.SetOpacity(hovered, _down ? 0.7f : 0.82f);
        bool pressed = active && Input.IsMousePressed(MouseButton.Left);
        if (pressed && !_down && hit >= 0)
            Activate(lobby, hit);
        _down = pressed;
    }

    private void Activate(bool lobby, int hit)
    {
        if (_game is null)
            return;
        if (lobby)
        {
            if (hit == 0)
                _game.StartOffline();
            else if (hit == 1)
                _game.HostOnline();
            else
                _game.JoinOnline();
            return;
        }
        switch (hit)
        {
            case 0:
                _game.RequestRematch();
                break;
            case 1:
                _game.Resign();
                break;
            case 2:
                _game.ToggleDraw();
                break;
            case 3:
                _game.Invite();
                break;
        }
    }

    private static int Hit(UIDocument document, string[] buttons, float[] widths, float viewport, float x)
    {
        float total = 0f;
        int visible = 0;
        for (int i = 0; i < buttons.Length; i++)
        {
            if (!document.IsVisible(buttons[i]))
                continue;
            total += widths[i];
            visible++;
        }
        if (visible == 0)
            return -1;
        total += Spacing * (visible - 1);
        float cursor = (viewport - total) * 0.5f;
        for (int i = 0; i < buttons.Length; i++)
        {
            if (!document.IsVisible(buttons[i]))
                continue;
            if (x >= cursor && x <= cursor + widths[i])
                return i;
            cursor += widths[i] + Spacing;
        }
        return -1;
    }

    private static string StatusText(ChessGame game, ChessBoardView? board, ChessSnapshot snapshot, bool lobby, bool started, bool over, ChessSide side)
    {
        if (lobby)
            return "Select a game mode";
        if (!started || game.IsWaitingForOpponent)
            return "Waiting for opponent — send an invite";
        if (over)
            return ResultText(snapshot);
        bool mine = snapshot.Turn == side && side != ChessSide.None;
        string status;
        if (mine)
            status = "Your turn";
        else
            status = snapshot.Computer ? (game.IsComputerThinking ? "Computer is thinking…" : "Computer's turn") : "Opponent's turn";
        if (board is { InCheck: true })
            status += "   ·   CHECK!";
        return status;
    }

    private static string ResultText(ChessSnapshot snapshot)
    {
        string winner = snapshot.Result == ChessGameResult.WhiteWins ? "White wins" : snapshot.Result == ChessGameResult.BlackWins ? "Black wins" : "Draw";
        return snapshot.Reason switch
        {
            ChessEndReason.Checkmate => winner + " — checkmate",
            ChessEndReason.Resignation => winner + " — opponent resigned",
            ChessEndReason.DrawAgreement => "Draw — by agreement",
            ChessEndReason.Stalemate => "Draw — stalemate",
            ChessEndReason.FiftyMove => "Draw — fifty-move rule",
            ChessEndReason.ThreefoldRepetition => "Draw — threefold repetition",
            ChessEndReason.InsufficientMaterial => "Draw — insufficient material",
            _ => winner,
        };
    }
}
