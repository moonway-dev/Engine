using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Engine.Editor.Mcp;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class EditorMcpLifecycleTests
{
    [Fact]
    public async Task RestartMovesStatusFileAndDisposeCancelsPendingRequests()
    {
        string root = Path.Combine(Path.GetTempPath(), "editor-mcp-tests", Guid.NewGuid().ToString("N"));
        string first = Path.Combine(root, "First");
        string second = Path.Combine(root, "Second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        try
        {
            using var bridge = NewBridge(first);
            using var hub = new McpHub { Port = port, StatusPath = Path.Combine(first, "Cache", "mcp-server.json") };
            hub.Attach(bridge);
            hub.Start();
            Assert.True(File.Exists(hub.StatusPath));
            var request = Task.Run(() => Record.Exception(() => bridge.GetEngineInfo()));
            var queue = typeof(EditorMcpBridge).GetField("_queue", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(bridge)!;
            var count = queue.GetType().GetProperty("Count")!;
            Assert.True(SpinWait.SpinUntil(() => (int)count.GetValue(queue)! > 0, TimeSpan.FromSeconds(2)));
            bridge.Dispose();
            Assert.IsType<InvalidOperationException>(await request.WaitAsync(TimeSpan.FromSeconds(2)));
            hub.Dispose();
            Assert.False(File.Exists(hub.StatusPath));
            using var nextBridge = NewBridge(second);
            using var nextHub = new McpHub { Port = port, StatusPath = Path.Combine(second, "Cache", "mcp-server.json") };
            nextHub.Attach(nextBridge);
            nextHub.Start();
            Assert.True(File.Exists(nextHub.StatusPath));
            nextHub.Dispose();
            Assert.False(File.Exists(nextHub.StatusPath));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static EditorMcpBridge NewBridge(string root) => new(
        () => null, () => null, () => null, () => null, () => null, () => null, root);
}
