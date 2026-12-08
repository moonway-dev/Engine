namespace Engine.Core.Networking;

public sealed record KcpTransportSettings
{
    public int Port { get; init; } = NetworkTransports.DefaultPort;
    public bool NoDelay { get; init; } = true;
    public int Interval { get; init; } = 10;
    public int Timeout { get; init; } = 10000;
    public int FastResend { get; init; } = 2;
    public bool CongestionWindow { get; init; }
    public int SendWindowSize { get; init; } = 4096;
    public int ReceiveWindowSize { get; init; } = 4096;

    internal void Validate()
    {
        if (Interval is < 1 or > 5000 || Timeout < 1 || FastResend < 0
            || SendWindowSize is < 1 or > ushort.MaxValue || ReceiveWindowSize is < 2 or > ushort.MaxValue)
            throw new ArgumentException("Invalid KCP interval, timeout, fast resend or window size.");
    }
}
