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

    [Fact]
    public void BridgeListsAndWritesScriptsInArbitraryNestedDirectoriesOutsideScripts()
    {
        string root = Path.Combine(Path.GetTempPath(), "editor-mcp-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Arbitrary", "Deep"));
        Directory.CreateDirectory(Path.Combine(root, "Cache"));
        File.WriteAllText(Path.Combine(root, "Arbitrary", "Deep", "Existing.cs"), "existing");
        File.WriteAllText(Path.Combine(root, "Cache", "Ignored.cs"), "ignored");
        File.WriteAllText(Path.Combine(root, "Generated.g.cs"), "generated");
        try
        {
            using var bridge = NewBridge(root);
            IReadOnlyList<string> scripts = bridge.ListScripts();
            Assert.Contains("Arbitrary/Deep/Existing.cs", scripts);
            Assert.DoesNotContain("Cache/Ignored.cs", scripts);
            Assert.DoesNotContain("Generated.g.cs", scripts);
            bridge.WriteScript("Arbitrary/Deep/Created.cs", "created");
            Assert.Equal("created", bridge.ReadScript("Arbitrary/Deep/Created.cs"));
            Assert.True(File.Exists(Path.Combine(root, "Arbitrary", "Deep", "Created.cs")));
            Assert.Throws<TargetInvocationException>(() => bridge.WriteScript("Cache/Blocked.cs", "blocked"));
            Assert.False(File.Exists(Path.Combine(root, "Cache", "Blocked.cs")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static EditorMcpBridge NewBridge(string root) => new(
        () => null, () => null, () => null, () => null, () => null, () => null, root);
}
