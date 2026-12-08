using System.Net.Http;
using System.Text;
using System.Text.Json;
using Engine.Editor.Mcp;
using Engine.Mcp;
using Xunit;

namespace Engine.Tests.Mcp;

public sealed class McpServerTests
{
    private static McpServer CreateServer(SceneBridge bridge, int port) => new();

    [Fact]
    public async Task InitializeReturnsProtocolVersionAndServerInfo()
    {
        SceneBridge bridge = new(Path.GetTempPath());
        using McpServer server = CreateServer(bridge, 0);
        (string response, int status, string? session) = await server.HandleMessageAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""", null);
        Assert.Equal(200, status);
        Assert.NotNull(session);
        JsonElement result = JsonSerializer.Deserialize<JsonElement>(response);
        Assert.Equal("2025-06-18", result.GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.Equal("Engine", result.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
    }

    [Fact]
    public async Task ToolsListExposesEveryTool()
    {
        SceneBridge bridge = new(Path.GetTempPath());
        using McpServer server = CreateServer(bridge, 0);
        (string response, int status, string? _) = await server.HandleMessageAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", null);
        Assert.Equal(200, status);
        JsonElement result = JsonSerializer.Deserialize<JsonElement>(response);
        JsonElement tools = result.GetProperty("result").GetProperty("tools");
        Assert.Equal(McpTools.All.Count, tools.GetArrayLength());
        HashSet<string> names = tools.EnumerateArray().Select(tool => tool.GetProperty("name").GetString()!).ToHashSet();
        Assert.Contains("create_object", names);
        Assert.Contains("set_transform", names);
        Assert.Contains("screenshot", names);
    }

    [Fact]
    public async Task ToolCallReportsToolErrorsAsIsError()
    {
        SceneBridge bridge = new(Path.GetTempPath());
        using McpServer server = CreateServer(bridge, 0);
        (string response, int status, string? _) = await server.HandleMessageAsync(
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_object","arguments":{"name":"Missing"}}}""", null);
        Assert.Equal(200, status);
        JsonElement result = JsonSerializer.Deserialize<JsonElement>(response);
        Assert.True(result.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Contains("Error:", result.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task UnknownMethodReturnsMethodNotFound()
    {
        SceneBridge bridge = new(Path.GetTempPath());
        using McpServer server = CreateServer(bridge, 0);
        (string response, int status, string? _) = await server.HandleMessageAsync("""{"jsonrpc":"2.0","id":4,"method":"resources/list"}""", null);
        Assert.Equal(200, status);
        JsonElement result = JsonSerializer.Deserialize<JsonElement>(response);
        Assert.Equal(-32601, result.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task BrokenJsonReturnsParseError()
    {
        SceneBridge bridge = new(Path.GetTempPath());
        using McpServer server = CreateServer(bridge, 0);
        (string response, int status, string? _) = await server.HandleMessageAsync("{not json", null);
        Assert.Equal(400, status);
        Assert.Contains("-32700", response);
    }

    [Fact]
    public async Task NotificationReturnsAcceptedWithoutBody()
    {
        SceneBridge bridge = new(Path.GetTempPath());
        using McpServer server = CreateServer(bridge, 0);
        (string response, int status, string? _) = await server.HandleMessageAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", null);
        Assert.Equal(202, status);
        Assert.Equal(string.Empty, response);
    }

    [Fact]
    public async Task HttpRoundTripServesInitializeAndTools()
    {
        SceneBridge bridge = new(Path.GetTempPath());
        using McpServer server = CreateServer(bridge, 0);
        int port = FreePort();
        server.Start(bridge, new McpServerOptions { Port = port, StatusPath = null });
        try
        {
            Assert.True(server.IsRunning);
            using HttpClient client = new();
            using HttpRequestMessage initialize = new(HttpMethod.Post, $"http://127.0.0.1:{port}/mcp")
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""", Encoding.UTF8, "application/json"),
            };
            using HttpResponseMessage initializeResponse = await client.SendAsync(initialize);
            initializeResponse.EnsureSuccessStatusCode();
            Assert.NotNull(initializeResponse.Headers.GetValues("Mcp-Session-Id").FirstOrDefault());
            string session = initializeResponse.Headers.GetValues("Mcp-Session-Id").First();
            using HttpRequestMessage call = new(HttpMethod.Post, $"http://127.0.0.1:{port}/mcp")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        jsonrpc = "2.0",
                        id = 2,
                        method = "tools/call",
                        @params = new { name = "create_object", arguments = new { name = "HttpCar" } },
                    }), Encoding.UTF8, "application/json"),
            };
            call.Headers.Add("Mcp-Session-Id", session);
            using HttpResponseMessage callResponse = await client.SendAsync(call);
            callResponse.EnsureSuccessStatusCode();
            JsonElement result = JsonSerializer.Deserialize<JsonElement>(await callResponse.Content.ReadAsStringAsync());
            string text = result.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            Assert.Equal("HttpCar", JsonDocument.Parse(text).RootElement.GetProperty("name").GetString());
            Assert.Equal(1, server.ClientCount);
        }
        finally
        {
            server.Stop();
            Assert.False(server.IsRunning);
        }
    }

    [Fact]
    public void StartAndStopWritesStatusFile()
    {
        SceneBridge bridge = new(Path.GetTempPath());
        using McpServer server = CreateServer(bridge, 0);
        string status = Path.Combine(Path.GetTempPath(), $"mcp-status-{Guid.NewGuid():N}.json");
        int port = FreePort();
        server.Start(bridge, new McpServerOptions { Port = port, StatusPath = status });
        try
        {
            Assert.True(File.Exists(status));
            JsonElement statusJson = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(status));
            Assert.Equal(port, statusJson.GetProperty("port").GetInt32());
        }
        finally
        {
            server.Stop();
        }
        Assert.False(File.Exists(status));
    }

    [Fact]
    public async Task BindingSwapPreservesInFlightHttpAndSessionAndCanRollBack()
    {
        string root = Path.Combine(Path.GetTempPath(), "mcp-swap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string firstPath = Path.Combine(root, "first.json");
        string secondPath = Path.Combine(root, "second.json");
        var oldBridge = System.Reflection.DispatchProxy.Create<IMcpEngineBridge, BlockingBridge>();
        var blocking = (BlockingBridge)oldBridge;
        var newBridge = new SceneBridge(root);
        newBridge.Scene.Name = "New scene";
        using var server = new McpServer();
        int port = FreePort();
        server.Start(oldBridge, new McpServerOptions { Port = port, StatusPath = firstPath });
        using var client = new HttpClient();
        string endpoint = $"http://127.0.0.1:{port}/mcp";
        try
        {
            using var init = await client.PostAsync(endpoint, new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize"}""", Encoding.UTF8, "application/json"));
            string session = init.Headers.GetValues("Mcp-Session-Id").Single();
            Task<string> oldRequest = Call(session);
            Assert.True(blocking.Entered.Wait(TimeSpan.FromSeconds(5)));
            McpBindingSnapshot original = server.SwapBinding(newBridge, secondPath);
            Assert.False(original.Drained.IsCompleted);
            Assert.False(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));
            Assert.Contains("New scene", await Call(session));
            Assert.Equal(1, server.ClientCount);
            McpBindingSnapshot newer = server.SwapBinding(original.Bridge, original.StatusPath);
            Assert.True(newer.Drained.IsCompleted);
            Assert.True(File.Exists(firstPath));
            Assert.False(File.Exists(secondPath));
            blocking.Release.Set();
            Assert.Contains("Old scene", await oldRequest.WaitAsync(TimeSpan.FromSeconds(5)));
            await original.Drained.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("Old scene", await Call(session));
            Assert.True(server.IsRunning);
            Assert.Equal(port, server.Port);
        }
        finally
        {
            blocking.Release.Set();
            server.Stop();
            Directory.Delete(root, true);
        }

        async Task<string> Call(string session)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, endpoint)
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"engine_info","arguments":{}}}""", Encoding.UTF8, "application/json")
            };
            request.Headers.Add("Mcp-Session-Id", session);
            using HttpResponseMessage response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync();
        }
    }

    [Fact]
    public async Task FailedStatusPreparationPreservesOriginalBindingAndStatus()
    {
        string root = Path.Combine(Path.GetTempPath(), "mcp-swap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string first = Path.Combine(root, "first.json");
        string occupied = Path.Combine(root, "occupied.json");
        File.WriteAllText(occupied, "unrelated");
        var original = new SceneBridge(root);
        original.Scene.Name = "Original";
        using var server = new McpServer();
        server.Start(original, new McpServerOptions { Port = FreePort(), StatusPath = first });
        try
        {
            Assert.Throws<IOException>(() => server.SwapBinding(new SceneBridge(root), occupied));
            Assert.True(File.Exists(first));
            Assert.Equal("unrelated", File.ReadAllText(occupied));
            Assert.Contains("Original", (await server.HandleMessageAsync(EngineInfoRequest, null)).Response);
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally
        {
            server.Stop();
            Directory.Delete(root, true);
        }
    }

    private const string EngineInfoRequest = """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"engine_info","arguments":{}}}""";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DispatchPauseDrainsActiveHttpAndResumesOnFinalBinding(bool failStatusSwap)
    {
        string root = Path.Combine(Path.GetTempPath(), "mcp-pause-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string originalPath = Path.Combine(root, "first.json");
        string candidatePath = Path.Combine(root, "second.json");
        if (failStatusSwap)
            File.WriteAllText(candidatePath, "unrelated");
        var oldBridge = System.Reflection.DispatchProxy.Create<IMcpEngineBridge, BlockingBridge>();
        var blocking = (BlockingBridge)oldBridge;
        var newBridge = new SceneBridge(root);
        newBridge.Scene.Name = "New scene";
        int port = FreePort();
        using var hub = new McpHub { Port = port, StatusPath = originalPath };
        hub.Attach(oldBridge);
        using var client = new HttpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string endpoint = $"http://127.0.0.1:{port}/mcp";
        try
        {
            hub.Start();
            string status = File.ReadAllText(originalPath);
            string activeSession = await Initialize();
            string waitingSession = await Initialize();
            Task<string> active = Call(activeSession);
            Assert.True(blocking.Entered.Wait(TimeSpan.FromSeconds(5)));
            using IDisposable pause = hub.PauseDispatch(out Task drained);
            Assert.False(drained.IsCompleted);
            Task<string> waiting = Call(waitingSession);
            while (hub.Server.ClientCount < 2)
                await Task.Delay(10, timeout.Token);
            Assert.False(waiting.IsCompleted);

            blocking.Release.Set();
            await drained.WaitAsync(timeout.Token);
            Assert.Contains("Old scene", await active);
            Assert.False(waiting.IsCompleted);

            if (failStatusSwap)
            {
                Assert.Throws<IOException>(() => hub.SwapBinding(newBridge, candidatePath));
                Assert.Equal(originalPath, hub.StatusPath);
                Assert.Equal(status, File.ReadAllText(originalPath));
                Assert.Equal("unrelated", File.ReadAllText(candidatePath));
            }
            else
            {
                McpBindingSnapshot previous = hub.SwapBinding(newBridge, candidatePath);
                Assert.Same(oldBridge, previous.Bridge);
                Assert.True(previous.Drained.IsCompletedSuccessfully);
                Assert.Equal(candidatePath, hub.StatusPath);
                Assert.False(File.Exists(originalPath));
                Assert.Equal(status, File.ReadAllText(candidatePath));
            }

            Assert.False(waiting.IsCompleted);
            Assert.True(hub.Server.IsRunning);
            Assert.Equal(port, hub.Server.Port);
            Assert.Equal(2, hub.Server.ClientCount);
            pause.Dispose();
            string expectedScene = failStatusSwap ? "Old scene" : "New scene";
            Assert.Contains(expectedScene, await waiting);
            Assert.Contains(expectedScene, await Call(activeSession));
        }
        finally
        {
            blocking.Release.Set();
            hub.Stop();
            Directory.Delete(root, true);
        }

        async Task<string> Initialize()
        {
            using var content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize"}""", Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(endpoint, content, timeout.Token);
            response.EnsureSuccessStatusCode();
            return response.Headers.GetValues("Mcp-Session-Id").Single();
        }

        async Task<string> Call(string session)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(EngineInfoRequest, Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("Mcp-Session-Id", session);
            using var response = await client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            Assert.Equal(session, response.Headers.GetValues("Mcp-Session-Id").Single());
            return await response.Content.ReadAsStringAsync(timeout.Token);
        }
    }

    [Fact]
    public async Task DisabledHubRetargetsWithoutStartingAndKeepsPauseOnEnable()
    {
        string root = Path.Combine(Path.GetTempPath(), "mcp-disabled-" + Guid.NewGuid().ToString("N"));
        string originalPath = Path.Combine(root, "first.json");
        string candidatePath = Path.Combine(root, "second.json");
        var original = new SceneBridge(root);
        var candidate = new SceneBridge(root);
        candidate.Scene.Name = "New scene";
        using var hub = new McpHub { Port = FreePort(), StatusPath = originalPath };
        hub.Attach(original);
        try
        {
            using IDisposable pause = hub.PauseDispatch(out Task drained);
            Assert.True(drained.IsCompletedSuccessfully);
            McpBindingSnapshot previous = hub.SwapBinding(candidate, candidatePath);
            Assert.Same(original, previous.Bridge);
            Assert.Equal(originalPath, previous.StatusPath);
            Assert.True(previous.Drained.IsCompletedSuccessfully);
            Assert.False(hub.Server.IsRunning);
            Assert.False(File.Exists(originalPath));
            Assert.False(File.Exists(candidatePath));

            hub.Start();
            Assert.True(File.Exists(candidatePath));
            Assert.False(File.Exists(originalPath));
            var pending = hub.Server.HandleMessageAsync(EngineInfoRequest, null);
            Assert.False(pending.IsCompleted);
            pause.Dispose();
            Assert.Contains("New scene", (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Response);
        }
        finally
        {
            hub.Stop();
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task WaitingDispatchCanBeCanceledBeforeResume()
    {
        using var server = new McpServer();
        using IDisposable pause = server.PauseDispatch(out Task drained);
        using var cancellation = new CancellationTokenSource();
        var pending = server.HandleMessageAsync(EngineInfoRequest, null, cancellation.Token);
        Assert.True(drained.IsCompletedSuccessfully);
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    public class BlockingBridge : System.Reflection.DispatchProxy
    {
        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IMcpEngineBridge.GetEngineInfo))
                throw new NotSupportedException();
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(5));
            return new McpSceneInfo("Old scene", null, false, "Stopped", 0, 0, new Dictionary<string, object?>(), null);
        }
    }

    private static int FreePort()
    {
        using System.Net.Sockets.TcpListener listener = new(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
