using Engine.Core.Networking;

namespace Engine.Scene;

[InspectorCategory("Networking")]
public sealed class KcpTransport : NetworkTransportComponent
{
    [InspectorGroup("Transport Configuration")]
    public int Port { get; set; } = NetworkTransports.DefaultPort;

    [InspectorGroup("Transport Configuration")]
    public bool NoDelay { get; set; } = true;

    [InspectorGroup("Transport Configuration")]
    public int Interval { get; set; } = 10;

    [InspectorGroup("Transport Configuration")]
    public int Timeout { get; set; } = 10000;

    [InspectorGroup("Advanced")]
    public int FastResend { get; set; } = 2;

    [InspectorGroup("Advanced")]
    public bool CongestionWindow { get; set; }

    [InspectorGroup("Advanced")]
    public int SendWindowSize { get; set; } = 4096;

    [InspectorGroup("Advanced")]
    public int ReceiveWindowSize { get; set; } = 4096;

    public override INetworkTransport CreateTransport() => new KcpNetworkTransport(new KcpTransportSettings
    {
        Port = Port,
        NoDelay = NoDelay,
        Interval = Interval,
        Timeout = Timeout,
        FastResend = FastResend,
        CongestionWindow = CongestionWindow,
        SendWindowSize = SendWindowSize,
        ReceiveWindowSize = ReceiveWindowSize,
    });
}
