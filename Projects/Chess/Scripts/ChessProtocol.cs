using Engine.Scene;
using System.Buffers.Binary;

public sealed record ChessMoveCommand(byte From, byte To, byte Promotion);

public sealed record ChessActionCommand(byte Kind);

public sealed class ChessSnapshot
{
    public const byte ActionResign = 1;
    public const byte ActionDrawOffer = 2;
    public const byte ActionDrawAccept = 3;
    public const byte ActionDrawDecline = 4;
    public const byte ActionRematch = 5;

    public ChessGameResult Result;
    public ChessEndReason Reason;
    public ChessFlags Flags;
    public ChessSide Turn;
    public byte WhitePlayer;
    public byte BlackPlayer;
    public readonly List<ChessMove> Moves = [];

    public bool IsOver => Result != ChessGameResult.Ongoing;
    public int Ply => Moves.Count;
    public bool Computer => (Flags & ChessFlags.ComputerOpponent) != 0;
    public ChessMove LastMove => Moves.Count > 0 ? Moves[^1] : ChessMove.None;

    public ChessSide SideOfPlayer(byte player)
    {
        if (player == 0)
            return ChessSide.None;
        if (player == WhitePlayer)
            return ChessSide.White;
        if (player == BlackPlayer)
            return ChessSide.Black;
        return ChessSide.None;
    }

    public bool DrawOfferedTo(ChessSide side) => side switch
    {
        ChessSide.White => (Flags & ChessFlags.BlackDrawOffer) != 0,
        ChessSide.Black => (Flags & ChessFlags.WhiteDrawOffer) != 0,
        _ => false,
    };

    public bool RematchRequested(ChessSide side) => side switch
    {
        ChessSide.White => (Flags & ChessFlags.WhiteRematch) != 0,
        ChessSide.Black => (Flags & ChessFlags.BlackRematch) != 0,
        _ => false,
    };
}

public static class ChessStateCodec
{
    public const ushort Magic = 0x4843;
    public const byte Version = 1;
    public const int HeaderBytes = 11;
    public const int MaxMoves = (NetworkIdentity.MaxPresentationStateBytes - HeaderBytes) / sizeof(ushort);

    public static byte[] Encode(ChessGameResult result, ChessEndReason reason, ChessFlags flags, ChessSide turn, byte whitePlayer, byte blackPlayer, IReadOnlyList<ChessMove> moves)
    {
        int count = Math.Min(moves.Count, MaxMoves);
        byte[] data = new byte[HeaderBytes + count * sizeof(ushort)];
        BinaryPrimitives.WriteUInt16LittleEndian(data, Magic);
        data[2] = Version;
        data[3] = (byte)result;
        data[4] = (byte)reason;
        data[5] = (byte)flags;
        data[6] = turn == ChessSide.Black ? (byte)1 : (byte)0;
        data[7] = whitePlayer;
        data[8] = blackPlayer;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(9), (ushort)count);
        for (int i = 0; i < count; i++)
        {
            ChessMove move = moves[i];
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(HeaderBytes + i * sizeof(ushort)),
                (ushort)(move.From | (move.To << 6) | (move.Promotion << 12)));
        }
        return data;
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, out ChessSnapshot snapshot)
    {
        snapshot = new ChessSnapshot();
        if (data.Length < HeaderBytes || BinaryPrimitives.ReadUInt16LittleEndian(data) != Magic || data[2] != Version)
            return false;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data[9..]);
        if (count > MaxMoves || data.Length != HeaderBytes + count * sizeof(ushort))
            return false;
        snapshot.Result = (ChessGameResult)data[3];
        snapshot.Reason = (ChessEndReason)data[4];
        snapshot.Flags = (ChessFlags)data[5];
        snapshot.Turn = data[6] == 1 ? ChessSide.Black : ChessSide.White;
        snapshot.WhitePlayer = data[7];
        snapshot.BlackPlayer = data[8];
        for (int i = 0; i < count; i++)
        {
            ushort raw = BinaryPrimitives.ReadUInt16LittleEndian(data[(HeaderBytes + i * sizeof(ushort))..]);
            snapshot.Moves.Add(new ChessMove((byte)(raw & 63), (byte)((raw >> 6) & 63), (byte)((raw >> 12) & 15)));
        }
        return true;
    }
}
