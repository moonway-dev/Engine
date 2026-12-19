using System.Threading;
using System.Diagnostics;
using System.Runtime.CompilerServices;

public enum ChessSide : byte
{
    White,
    Black,
    None
}

public enum ChessPieceType : byte
{
    None,
    Pawn,
    Knight,
    Bishop,
    Rook,
    Queen,
    King
}

public enum ChessGameResult : byte
{
    Ongoing,
    WhiteWins,
    BlackWins,
    Draw
}

public enum ChessEndReason : byte
{
    None,
    Checkmate,
    Stalemate,
    Resignation,
    DrawAgreement,
    FiftyMove,
    ThreefoldRepetition,
    InsufficientMaterial
}

[Flags]
public enum ChessFlags : byte
{
    None = 0,
    WhiteDrawOffer = 1,
    BlackDrawOffer = 2,
    WhiteRematch = 4,
    BlackRematch = 8,
    ComputerOpponent = 16
}

public readonly record struct ChessMove(byte From, byte To, byte Promotion = 0)
{
    public static readonly ChessMove None = new(255, 255, 0);
    public bool IsValid => From < 64 && To < 64 && From != To;
    public string Uci => $"{Squares.Name(From)}{Squares.Name(To)}{(Promotion != 0 ? ((char)('a' + Promotion)) : string.Empty)}";
}

public static class Squares
{
    public static int File(int square) => square & 7;
    public static int Rank(int square) => square >> 3;
    public static int Of(int file, int rank) => rank * 8 + file;
    public static string Name(int square) => $"{(char)('a' + (square & 7))}{(square >> 3) + 1}";
}

public static class Pieces
{
    public static byte Make(ChessSide side, ChessPieceType type) => (byte)(((int)side << 3) | (int)type);
    public static ChessSide Side(byte piece) => piece == 0 ? ChessSide.None : (ChessSide)(piece >> 3);
    public static ChessPieceType Type(byte piece) => (ChessPieceType)(piece & 7);
    public static bool Is(byte piece, ChessSide side) => piece != 0 && (piece >> 3) == (int)side;
    public static byte Other(byte piece) => piece == 0 ? (byte)0 : (byte)(piece ^ 8);
    public static int Value(ChessPieceType type) => type switch
    {
        ChessPieceType.Pawn => 100,
        ChessPieceType.Knight => 320,
        ChessPieceType.Bishop => 330,
        ChessPieceType.Rook => 500,
        ChessPieceType.Queen => 900,
        ChessPieceType.King => 20000,
        _ => 0
    };
}

public struct ChessUndo
{
    public byte Captured;
    public int CapturedSquare;
    public bool EnPassantCapture;
    public int Castling;
    public int EnPassant;
    public int Halfmove;
    public ulong Hash;
}

public static class Zobrist
{
    public static readonly ulong[] Piece = new ulong[16 * 64];
    public static readonly ulong[] Castling = new ulong[16];
    public static readonly ulong[] EnPassantFile = new ulong[8];
    public static readonly ulong Side;

    static Zobrist()
    {
        ulong state = 0x9E3779B97F4A7C15UL;
        for (int i = 0; i < Piece.Length; i++)
            Piece[i] = Next(ref state);
        for (int i = 0; i < Castling.Length; i++)
            Castling[i] = Next(ref state);
        for (int i = 0; i < EnPassantFile.Length; i++)
            EnPassantFile[i] = Next(ref state);
        Side = Next(ref state);
    }

    private static ulong Next(ref ulong state)
    {
        state ^= state << 13;
        state ^= state >> 7;
        state ^= state << 17;
        return state;
    }
}

public sealed class ChessPosition
{
    private static readonly int[] KnightOffsets = [17, 15, 10, 6, -17, -15, -10, -6];
    private static readonly int[] KnightFileOffsets = [1, -1, 2, -2, -1, 1, -2, 2];
    private static readonly int[] KingOffsets = [8, -8, 1, -1, 9, 7, -9, -7];
    private static readonly int[] KingFileOffsets = [0, 0, 1, -1, 1, -1, -1, 1];
    private static readonly int[] BishopOffsets = [9, 7, -9, -7];
    private static readonly int[] BishopFileOffsets = [1, -1, -1, 1];
    private static readonly int[] BishopRankOffsets = [1, 1, -1, -1];
    private static readonly int[] RookOffsets = [8, -8, 1, -1];
    private static readonly int[] RookFileOffsets = [0, 0, 1, -1];
    private static readonly int[] RookRankOffsets = [1, -1, 0, 0];
    private static readonly int[] CastleMask = new int[64];
    private readonly int[] _kings = new int[2];
    private readonly List<ulong> _hashes = [];

    public readonly byte[] Board = new byte[64];
    public readonly List<ChessMove> Moves = [];
    public ChessSide Turn;
    public int CastlingRights;
    public int EnPassant = -1;
    public int HalfmoveClock;
    public int FullmoveNumber = 1;
    public ulong Hash;

    static ChessPosition()
    {
        for (int i = 0; i < 64; i++)
            CastleMask[i] = 15;
        CastleMask[4] = 12;
        CastleMask[0] = 13;
        CastleMask[7] = 14;
        CastleMask[60] = 3;
        CastleMask[56] = 7;
        CastleMask[63] = 11;
    }

    public int KingSquare(ChessSide side) => _kings[(int)side];
    public IReadOnlyList<ulong> Hashes => _hashes;

    public void ResetTracking()
    {
        for (int square = 0; square < 64; square++)
        {
            if (Board[square] == Pieces.Make(ChessSide.White, ChessPieceType.King)) _kings[0] = square;
            if (Board[square] == Pieces.Make(ChessSide.Black, ChessPieceType.King)) _kings[1] = square;
        }
        Moves.Clear();
        Hash = ComputeHash();
        _hashes.Clear();
        _hashes.Add(Hash);
    }

    public static ChessSide Opponent(ChessSide side) => side == ChessSide.White ? ChessSide.Black : ChessSide.White;

    public void Reset()
    {
        Array.Clear(Board);
        for (int file = 0; file < 8; file++)
        {
            Board[file + 8] = Pieces.Make(ChessSide.White, ChessPieceType.Pawn);
            Board[file + 48] = Pieces.Make(ChessSide.Black, ChessPieceType.Pawn);
        }
        ChessPieceType[] back = [ChessPieceType.Rook, ChessPieceType.Knight, ChessPieceType.Bishop, ChessPieceType.Queen,
            ChessPieceType.King, ChessPieceType.Bishop, ChessPieceType.Knight, ChessPieceType.Rook];
        for (int file = 0; file < 8; file++)
        {
            Board[file] = Pieces.Make(ChessSide.White, back[file]);
            Board[file + 56] = Pieces.Make(ChessSide.Black, back[file]);
        }
        Turn = ChessSide.White;
        CastlingRights = 15;
        EnPassant = -1;
        HalfmoveClock = 0;
        FullmoveNumber = 1;
        _kings[0] = 4;
        _kings[1] = 60;
        Moves.Clear();
        Hash = ComputeHash();
        _hashes.Clear();
        _hashes.Add(Hash);
    }

    public ChessPosition Clone()
    {
        ChessPosition clone = new();
        Array.Copy(Board, clone.Board, 64);
        clone.Turn = Turn;
        clone.CastlingRights = CastlingRights;
        clone.EnPassant = EnPassant;
        clone.HalfmoveClock = HalfmoveClock;
        clone.FullmoveNumber = FullmoveNumber;
        clone.Hash = Hash;
        clone._kings[0] = _kings[0];
        clone._kings[1] = _kings[1];
        clone.Moves.AddRange(Moves);
        clone._hashes.AddRange(_hashes);
        return clone;
    }

    private ulong ComputeHash()
    {
        ulong hash = 0;
        for (int square = 0; square < 64; square++)
            if (Board[square] != 0)
                hash ^= Zobrist.Piece[Board[square] * 64 + square];
        if (Turn == ChessSide.Black)
            hash ^= Zobrist.Side;
        hash ^= Zobrist.Castling[CastlingRights];
        if (EnPassant >= 0)
            hash ^= Zobrist.EnPassantFile[EnPassant & 7];
        return hash;
    }

    public bool IsAttacked(int square, ChessSide by)
    {
        int file = square & 7;
        int rank = square >> 3;
        byte pawn = Pieces.Make(by, ChessPieceType.Pawn);
        int pawnSource = by == ChessSide.White ? square - 8 : square + 8;
        if (file > 0 && pawnSource - 1 >= 0 && pawnSource - 1 < 64 && Board[pawnSource - 1] == pawn) return true;
        if (file < 7 && pawnSource + 1 >= 0 && pawnSource + 1 < 64 && Board[pawnSource + 1] == pawn) return true;
        byte knight = Pieces.Make(by, ChessPieceType.Knight);
        for (int i = 0; i < 8; i++)
        {
            int target = square + KnightOffsets[i];
            if (target >= 0 && target < 64 && file + KnightFileOffsets[i] >= 0 && file + KnightFileOffsets[i] < 8 && Board[target] == knight)
                return true;
        }
        byte king = Pieces.Make(by, ChessPieceType.King);
        for (int i = 0; i < 8; i++)
        {
            int target = square + KingOffsets[i];
            if (target >= 0 && target < 64 && file + KingFileOffsets[i] >= 0 && file + KingFileOffsets[i] < 8 && Board[target] == king)
                return true;
        }
        byte bishop = Pieces.Make(by, ChessPieceType.Bishop);
        byte rook = Pieces.Make(by, ChessPieceType.Rook);
        byte queen = Pieces.Make(by, ChessPieceType.Queen);
        for (int i = 0; i < 4; i++)
        {
            int target = square + BishopOffsets[i];
            int targetFile = file + BishopFileOffsets[i];
            while (target >= 0 && target < 64 && targetFile >= 0 && targetFile < 8)
            {
                byte piece = Board[target];
                if (piece != 0)
                {
                    if (piece == bishop || piece == queen) return true;
                    break;
                }
                target += BishopOffsets[i];
                targetFile += BishopFileOffsets[i];
            }
            target = square + RookOffsets[i];
            targetFile = file + RookFileOffsets[i];
            while (target >= 0 && target < 64 && targetFile >= 0 && targetFile < 8)
            {
                byte piece = Board[target];
                if (piece != 0)
                {
                    if (piece == rook || piece == queen) return true;
                    break;
                }
                target += RookOffsets[i];
                targetFile += RookFileOffsets[i];
            }
        }
        return false;
    }

    public bool InCheck(ChessSide side) => IsAttacked(_kings[(int)side], Opponent(side));

    public int GenerateMoves(Span<ChessMove> buffer)
    {
        int count = 0;
        ChessSide us = Turn;
        ChessSide them = Opponent(us);
        for (int from = 0; from < 64; from++)
        {
            byte piece = Board[from];
            if (!Pieces.Is(piece, us))
                continue;
            int file = from & 7;
            int rank = from >> 3;
            switch ((ChessPieceType)(piece & 7))
            {
                case ChessPieceType.Pawn:
                {
                    int forward = us == ChessSide.White ? 8 : -8;
                    int startRank = us == ChessSide.White ? 1 : 6;
                    int promotionRank = us == ChessSide.White ? 7 : 0;
                    int one = from + forward;
                    if (Board[one] == 0)
                    {
                        AddPawn(buffer, ref count, from, one, (one >> 3) == promotionRank);
                        int two = from + forward * 2;
                        if (rank == startRank && Board[two] == 0)
                            buffer[count++] = new ChessMove((byte)from, (byte)two, 0);
                    }
                    for (int delta = -1; delta <= 1; delta += 2)
                    {
                        int newFile = file + delta;
                        if (newFile < 0 || newFile > 7)
                            continue;
                        int to = one + delta;
                        byte target = Board[to];
                        if (target != 0 && Pieces.Is(target, them))
                            AddPawn(buffer, ref count, from, to, (to >> 3) == promotionRank);
                        else if (to == EnPassant && target == 0)
                            buffer[count++] = new ChessMove((byte)from, (byte)to, 0);
                    }
                    break;
                }
                case ChessPieceType.Knight:
                    for (int i = 0; i < 8; i++)
                    {
                        int to = from + KnightOffsets[i];
                        int newFile = file + KnightFileOffsets[i];
                        if (to < 0 || to > 63 || newFile < 0 || newFile > 7 || Pieces.Is(Board[to], us))
                            continue;
                        buffer[count++] = new ChessMove((byte)from, (byte)to, 0);
                    }
                    break;
                case ChessPieceType.Bishop:
                    count += GenerateSlides(buffer, count, from, file, rank, BishopOffsets, BishopFileOffsets, BishopRankOffsets, us);
                    break;
                case ChessPieceType.Rook:
                    count += GenerateSlides(buffer, count, from, file, rank, RookOffsets, RookFileOffsets, RookRankOffsets, us);
                    break;
                case ChessPieceType.Queen:
                    count += GenerateSlides(buffer, count, from, file, rank, BishopOffsets, BishopFileOffsets, BishopRankOffsets, us);
                    count += GenerateSlides(buffer, count, from, file, rank, RookOffsets, RookFileOffsets, RookRankOffsets, us);
                    break;
                case ChessPieceType.King:
                {
                    for (int i = 0; i < 8; i++)
                    {
                        int to = from + KingOffsets[i];
                        int newFile = file + KingFileOffsets[i];
                        if (to < 0 || to > 63 || newFile < 0 || newFile > 7 || Pieces.Is(Board[to], us))
                            continue;
                        buffer[count++] = new ChessMove((byte)from, (byte)to, 0);
                    }
                    byte rook = Pieces.Make(us, ChessPieceType.Rook);
                    int kingSquare = us == ChessSide.White ? 4 : 60;
                    int kingside = us == ChessSide.White ? 1 : 4;
                    int queenside = us == ChessSide.White ? 2 : 8;
                    if (from == kingSquare && !IsAttacked(kingSquare, them))
                    {
                        if ((CastlingRights & kingside) != 0 && Board[kingSquare + 1] == 0 && Board[kingSquare + 2] == 0
                            && Board[kingSquare + 3] == rook && !IsAttacked(kingSquare + 1, them) && !IsAttacked(kingSquare + 2, them))
                            buffer[count++] = new ChessMove((byte)from, (byte)(kingSquare + 2), 0);
                        if ((CastlingRights & queenside) != 0 && Board[kingSquare - 1] == 0 && Board[kingSquare - 2] == 0
                            && Board[kingSquare - 3] == 0 && Board[kingSquare - 4] == rook
                            && !IsAttacked(kingSquare - 1, them) && !IsAttacked(kingSquare - 2, them))
                            buffer[count++] = new ChessMove((byte)from, (byte)(kingSquare - 2), 0);
                    }
                    break;
                }
            }
        }
        int pseudo = count;
        count = 0;
        for (int i = 0; i < pseudo; i++)
        {
            ChessMove move = buffer[i];
            ChessUndo undo = Make(move);
            bool legal = !IsAttacked(_kings[(int)us], them);
            Unmake(move, undo);
            if (legal)
                buffer[count++] = move;
        }
        return count;
    }

    private static void AddPawn(Span<ChessMove> buffer, ref int count, int from, int to, bool promotion)
    {
        if (!promotion)
        {
            buffer[count++] = new ChessMove((byte)from, (byte)to, 0);
            return;
        }
        for (byte piece = (byte)ChessPieceType.Queen; piece >= (byte)ChessPieceType.Knight; piece--)
            buffer[count++] = new ChessMove((byte)from, (byte)to, piece);
    }

    private int GenerateSlides(Span<ChessMove> buffer, int count, int from, int file, int rank, int[] offsets, int[] fileOffsets, int[] rankOffsets, ChessSide us)
    {
        int start = count;
        for (int i = 0; i < 4; i++)
        {
            int to = from + offsets[i];
            int toFile = file + fileOffsets[i];
            int toRank = rank + rankOffsets[i];
            while (toFile >= 0 && toFile < 8 && toRank >= 0 && toRank < 8)
            {
                byte target = Board[to];
                if (Pieces.Is(target, us))
                    break;
                buffer[count++] = new ChessMove((byte)from, (byte)to, 0);
                if (target != 0)
                    break;
                to += offsets[i];
                toFile += fileOffsets[i];
                toRank += rankOffsets[i];
            }
        }
        return count - start;
    }

    public ChessUndo Make(ChessMove move)
    {
        ChessUndo undo = new()
        {
            Castling = CastlingRights,
            EnPassant = EnPassant,
            Halfmove = HalfmoveClock,
            Hash = Hash,
            CapturedSquare = -1
        };
        byte piece = Board[move.From];
        ChessSide us = Pieces.Side(piece);
        byte captured = Board[move.To];
        Hash ^= Zobrist.Piece[(piece) * 64 + move.From];
        Board[move.From] = 0;
        if (captured != 0)
        {
            Hash ^= Zobrist.Piece[(captured) * 64 + move.To];
            undo.Captured = captured;
            undo.CapturedSquare = move.To;
        }
        byte placed = piece;
        if (move.Promotion != 0 && (piece & 7) == (byte)ChessPieceType.Pawn)
            placed = Pieces.Make(us, (ChessPieceType)move.Promotion);
        Board[move.To] = placed;
        Hash ^= Zobrist.Piece[(placed) * 64 + move.To];
        if ((piece & 7) == (byte)ChessPieceType.Pawn && move.To == EnPassant && captured == 0)
        {
            int captureSquare = move.To + (us == ChessSide.White ? -8 : 8);
            undo.Captured = Board[captureSquare];
            undo.CapturedSquare = captureSquare;
            undo.EnPassantCapture = true;
            Hash ^= Zobrist.Piece[(undo.Captured) * 64 + captureSquare];
            Board[captureSquare] = 0;
        }
        if ((piece & 7) == (byte)ChessPieceType.King)
        {
            _kings[(int)us] = move.To;
            int fileDelta = (move.To & 7) - (move.From & 7);
            if (fileDelta == 2)
                MoveRook(move.From + 3, move.From + 1);
            else if (fileDelta == -2)
                MoveRook(move.From - 4, move.From - 1);
        }
        Hash ^= Zobrist.Castling[CastlingRights];
        CastlingRights &= CastleMask[move.From] & CastleMask[move.To];
        Hash ^= Zobrist.Castling[CastlingRights];
        if (EnPassant >= 0)
            Hash ^= Zobrist.EnPassantFile[EnPassant & 7];
        EnPassant = -1;
        if ((piece & 7) == (byte)ChessPieceType.Pawn && Math.Abs(move.To - move.From) == 16)
        {
            EnPassant = (move.From + move.To) / 2;
            Hash ^= Zobrist.EnPassantFile[EnPassant & 7];
        }
        HalfmoveClock = (piece & 7) == (byte)ChessPieceType.Pawn || undo.Captured != 0 ? 0 : HalfmoveClock + 1;
        if (us == ChessSide.Black)
            FullmoveNumber++;
        Turn = Opponent(Turn);
        Hash ^= Zobrist.Side;
        Moves.Add(move);
        _hashes.Add(Hash);
        return undo;
    }

    private void MoveRook(int from, int to)
    {
        byte rook = Board[from];
        Hash ^= Zobrist.Piece[(rook) * 64 + from];
        Board[from] = 0;
        Board[to] = rook;
        Hash ^= Zobrist.Piece[(rook) * 64 + to];
    }

    public void Unmake(ChessMove move, ChessUndo undo)
    {
        Moves.RemoveAt(Moves.Count - 1);
        _hashes.RemoveAt(_hashes.Count - 1);
        Turn = Opponent(Turn);
        ChessSide us = Turn;
        byte placed = Board[move.To];
        byte piece = move.Promotion != 0 ? Pieces.Make(us, ChessPieceType.Pawn) : placed;
        Board[move.From] = piece;
        Board[move.To] = 0;
        if (undo.Captured != 0)
            Board[undo.CapturedSquare] = undo.Captured;
        if ((piece & 7) == (byte)ChessPieceType.King)
        {
            _kings[(int)us] = move.From;
            int fileDelta = (move.To & 7) - (move.From & 7);
            if (fileDelta == 2)
                MoveRook(move.From + 1, move.From + 3);
            else if (fileDelta == -2)
                MoveRook(move.From - 1, move.From - 4);
        }
        CastlingRights = undo.Castling;
        EnPassant = undo.EnPassant;
        HalfmoveClock = undo.Halfmove;
        if (us == ChessSide.Black)
            FullmoveNumber--;
        Hash = undo.Hash;
    }

    public bool TryNormalize(ChessMove move, out ChessMove normalized)
    {
        normalized = default;
        if (!move.IsValid)
            return false;
        Span<ChessMove> moves = stackalloc ChessMove[256];
        int count = GenerateMoves(moves);
        for (int i = 0; i < count; i++)
        {
            if (moves[i].From != move.From || moves[i].To != move.To)
                continue;
            if (moves[i].Promotion != 0)
            {
                if (move.Promotion < (byte)ChessPieceType.Knight || move.Promotion > (byte)ChessPieceType.Queen)
                    return false;
                normalized = new ChessMove(move.From, move.To, move.Promotion);
            }
            else
            {
                normalized = new ChessMove(move.From, move.To, 0);
            }
            return true;
        }
        return false;
    }

    public bool IsLegal(ChessMove move) => TryNormalize(move, out _);

    public bool TryMake(ChessMove move, out ChessMove normalized)
    {
        if (!TryNormalize(move, out normalized))
            return false;
        Make(normalized);
        return true;
    }

    public int RepetitionCount()
    {
        int count = 0;
        for (int i = _hashes.Count - 1; i >= 0; i -= 2)
            if (_hashes[i] == Hash)
                count++;
        return count;
    }

    public bool HasInsufficientMaterial()
    {
        bool onlyBishops = true;
        int minorCount = 0;
        int bishopColor = -1;
        for (int square = 0; square < 64; square++)
        {
            ChessPieceType type = Pieces.Type(Board[square]);
            if (type == ChessPieceType.None || type == ChessPieceType.King)
                continue;
            if (type == ChessPieceType.Pawn || type == ChessPieceType.Rook || type == ChessPieceType.Queen)
                return false;
            minorCount++;
            if (type == ChessPieceType.Knight)
                onlyBishops = false;
            else
            {
                int color = ((square >> 3) + (square & 7)) & 1;
                if (bishopColor == -1)
                    bishopColor = color;
                else if (bishopColor != color)
                    onlyBishops = false;
            }
        }
        if (minorCount <= 1)
            return true;
        return onlyBishops;
    }

    public ChessGameResult GetResult(out ChessEndReason reason)
    {
        Span<ChessMove> moves = stackalloc ChessMove[256];
        if (GenerateMoves(moves) == 0)
        {
            if (InCheck(Turn))
            {
                reason = ChessEndReason.Checkmate;
                return Turn == ChessSide.White ? ChessGameResult.BlackWins : ChessGameResult.WhiteWins;
            }
            reason = ChessEndReason.Stalemate;
            return ChessGameResult.Draw;
        }
        if (HalfmoveClock >= 100)
        {
            reason = ChessEndReason.FiftyMove;
            return ChessGameResult.Draw;
        }
        if (RepetitionCount() >= 3)
        {
            reason = ChessEndReason.ThreefoldRepetition;
            return ChessGameResult.Draw;
        }
        if (HasInsufficientMaterial())
        {
            reason = ChessEndReason.InsufficientMaterial;
            return ChessGameResult.Draw;
        }
        reason = ChessEndReason.None;
        return ChessGameResult.Ongoing;
    }
}

public sealed class ChessSearch
{
    private const int MateScore = 100000;
    private const int Infinity = 1000000;
    private static readonly (byte From, byte To)[] Opening =
    [
        (12, 28), (11, 27), (6, 21), (1, 18), (10, 26), (14, 22), (11, 19), (12, 20), (13, 23), (2, 19), (5, 22),
        (52, 36), (51, 35), (62, 45), (57, 42), (50, 34), (54, 46), (51, 43), (52, 44), (53, 47), (58, 45), (61, 42),
    ];

    private readonly Stopwatch _watch = new();
    private long _deadline;
    private long _nodes;
    private bool _aborted;
    private CancellationToken _token;

    private ChessSearch(CancellationToken token) => _token = token;

    public static ChessMove Find(ChessPosition position, int maxDepth, int timeLimitMilliseconds, int seed, CancellationToken token)
    {
        ChessSearch search = new(token);
        return search.Run(position, maxDepth, timeLimitMilliseconds, seed);
    }

    private ChessMove Run(ChessPosition position, int maxDepth, int timeLimitMilliseconds, int seed)
    {
        Span<ChessMove> root = stackalloc ChessMove[256];
        Span<int> scores = stackalloc int[256];
        int count = position.GenerateMoves(root);
        if (count == 0)
            return ChessMove.None;
        Random random = new(seed);
        if (position.Moves.Count < 8 && random.Next(4) != 0)
        {
            int pick = -1;
            int options = 0;
            for (int i = 0; i < count && pick < 0; i++)
                for (int j = 0; j < Opening.Length; j++)
                    if (Opening[j].From == root[i].From && Opening[j].To == root[i].To)
                    {
                        if (random.Next(++options) == 0)
                            pick = i;
                        break;
                    }
            if (pick >= 0)
                return root[pick];
        }
        _watch.Restart();
        _deadline = timeLimitMilliseconds * Stopwatch.Frequency / 1000L;
        OrderMoves(position, root, count, scores);
        ChessMove best = root[0];
        int window = position.Moves.Count < 20 ? 24 : 10;
        for (int depth = 1; depth <= maxDepth; depth++)
        {
            MoveToFront(root, count, best);
            int bestScore = -Infinity;
            ChessMove bestAtDepth = best;
            for (int i = 0; i < count; i++)
            {
                ChessUndo undo = position.Make(root[i]);
                int score = -Negamax(position, depth - 1, -Infinity, -(bestScore - window), 1);
                position.Unmake(root[i], undo);
                if (_aborted)
                    break;
                scores[i] = score;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestAtDepth = root[i];
                }
            }
            if (_aborted)
                break;
            int candidates = 0;
            for (int i = 0; i < count; i++)
                if (scores[i] >= bestScore - window)
                    candidates++;
            if (candidates > 1 && depth >= 2 && bestScore < MateScore - 1000 && random.Next(4) == 0)
            {
                int skip = random.Next(Math.Min(candidates, 3));
                int index = -1;
                for (int i = 0; i < count && skip >= 0; i++)
                    if (scores[i] >= bestScore - window)
                    {
                        index = i;
                        skip--;
                    }
                if (index >= 0)
                    bestAtDepth = root[index];
            }
            best = bestAtDepth;
            if (bestScore > MateScore - 1000 || _watch.ElapsedTicks > _deadline / 2)
                break;
        }
        return best;
    }

    private bool Expired()
    {
        if ((++_nodes & 2047) == 0 && (_watch.ElapsedTicks > _deadline || _token.IsCancellationRequested))
            _aborted = true;
        return _aborted;
    }

    private int Negamax(ChessPosition position, int depth, int alpha, int beta, int ply)
    {
        if (Expired())
            return 0;
        bool check = position.InCheck(position.Turn);
        if (depth <= 0 && !check)
            return Quiescence(position, alpha, beta, 0);
        Span<ChessMove> moves = stackalloc ChessMove[256];
        int count = position.GenerateMoves(moves);
        if (count == 0)
            return check ? -(MateScore - ply) : 0;
        OrderMoves(position, moves, count, stackalloc int[256]);
        for (int i = 0; i < count; i++)
        {
            ChessUndo undo = position.Make(moves[i]);
            int score = -Negamax(position, depth - 1, -beta, -alpha, ply + 1);
            position.Unmake(moves[i], undo);
            if (_aborted)
                return 0;
            if (score > alpha)
                alpha = score;
            if (alpha >= beta)
                break;
        }
        return alpha;
    }

    private int Quiescence(ChessPosition position, int alpha, int beta, int depth)
    {
        if (Expired())
            return 0;
        int stand = ChessEvaluation.Evaluate(position);
        if (stand >= beta)
            return beta;
        if (stand > alpha)
            alpha = stand;
        if (depth >= 4)
            return alpha;
        Span<ChessMove> moves = stackalloc ChessMove[256];
        int count = position.GenerateMoves(moves);
        OrderMoves(position, moves, count, stackalloc int[256]);
        for (int i = 0; i < count; i++)
        {
            ChessMove move = moves[i];
            bool pawn = (position.Board[move.From] & 7) == (byte)ChessPieceType.Pawn;
            if (position.Board[move.To] == 0 && move.Promotion == 0 && !(pawn && move.To == position.EnPassant))
                continue;
            ChessUndo undo = position.Make(move);
            int score = -Quiescence(position, -beta, -alpha, depth + 1);
            position.Unmake(move, undo);
            if (_aborted)
                return 0;
            if (score >= beta)
                return beta;
            if (score > alpha)
                alpha = score;
        }
        return alpha;
    }

    private static void MoveToFront(Span<ChessMove> moves, int count, ChessMove move)
    {
        for (int i = 1; i < count; i++)
            if (moves[i].Equals(move))
            {
                (moves[0], moves[i]) = (moves[i], moves[0]);
                return;
            }
    }

    private static void OrderMoves(ChessPosition position, Span<ChessMove> moves, int count, Span<int> scores)
    {
        for (int i = 0; i < count; i++)
        {
            byte victim = position.Board[moves[i].To];
            int score = 0;
            if (victim != 0)
                score = 1000 + Pieces.Value(Pieces.Type(victim)) * 10 - Pieces.Value(Pieces.Type(position.Board[moves[i].From])) / 10;
            else if (moves[i].To == position.EnPassant && (position.Board[moves[i].From] & 7) == (byte)ChessPieceType.Pawn)
                score = 1990;
            if (moves[i].Promotion != 0)
                score += 800 + Pieces.Value((ChessPieceType)moves[i].Promotion);
            scores[i] = score;
        }
        for (int i = 1; i < count; i++)
        {
            ChessMove move = moves[i];
            int score = scores[i];
            int j = i - 1;
            while (j >= 0 && scores[j] < score)
            {
                moves[j + 1] = moves[j];
                scores[j + 1] = scores[j];
                j--;
            }
            moves[j + 1] = move;
            scores[j + 1] = score;
        }
    }
}

public static class ChessEvaluation
{
    public static int Evaluate(ChessPosition position)
    {
        int heavy = 0;
        for (int square = 0; square < 64; square++)
        {
            ChessPieceType type = Pieces.Type(position.Board[square]);
            if (type != ChessPieceType.None && type != ChessPieceType.King && type != ChessPieceType.Pawn)
                heavy += Pieces.Value(type);
        }
        bool endgame = heavy < 2600;
        int score = 0;
        for (int square = 0; square < 64; square++)
        {
            byte piece = position.Board[square];
            if (piece == 0)
                continue;
            ChessPieceType type = Pieces.Type(piece);
            ChessSide side = Pieces.Side(piece);
            int sign = side == ChessSide.White ? 1 : -1;
            int file = square & 7;
            int rank = square >> 3;
            int relativeRank = side == ChessSide.White ? rank : 7 - rank;
            int centerDistance = Math.Min(Math.Abs(file - 3), Math.Abs(file - 4)) + Math.Min(Math.Abs(rank - 3), Math.Abs(rank - 4));
            int value = Pieces.Value(type);
            switch (type)
            {
                case ChessPieceType.Pawn:
                    value += relativeRank * relativeRank * 3 + (file is 3 or 4 ? 8 : file is 2 or 5 ? 3 : 0) + (relativeRank == 1 ? -6 : 0);
                    break;
                case ChessPieceType.Knight:
                    value += (3 - Math.Min(3, centerDistance)) * 9 - 14;
                    break;
                case ChessPieceType.Bishop:
                    value += (3 - Math.Min(3, centerDistance)) * 5;
                    break;
                case ChessPieceType.Rook:
                    value += relativeRank == 6 ? 18 : 0;
                    break;
                case ChessPieceType.Queen:
                    value += 2;
                    break;
                case ChessPieceType.King:
                    value += endgame ? (3 - Math.Min(3, centerDistance)) * 10 : centerDistance * 8;
                    break;
            }
            score += sign * value;
        }
        return position.Turn == ChessSide.White ? score : -score;
    }
}
