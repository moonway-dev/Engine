using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Engine.Assets;
using Engine.Backends.Null;
using Engine.Editor;
using Engine.Editor.Commands;
using Engine.Editor.Mcp;
using Engine.Mcp;
using Engine.Physics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Engine.Scripting;
using Xunit;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Tests.Rendering;

public sealed class ProjectSwitchEditorTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private readonly string _root = Directory.CreateTempSubdirectory("project-switch-editor-").FullName;
    private readonly string[] _initialLayers = PhysicsLayers.Names.ToArray();

    [Fact]
    public void ProjectOpenDrainsMcpAndCanRetryAfterStatusFailure()
    {
        string oldRoot = Path.Combine(_root, "Original");
        string nextRoot = Path.Combine(_root, "Candidate");
        var (oldProjectPath, oldScenePath) = WriteProject(oldRoot, "Original", 1.25f);
        var (nextProjectPath, nextScenePath) = WriteProject(nextRoot, "Candidate", 2.5f, "Missing.scene");
        string oldProjectText = File.ReadAllText(oldProjectPath);
        string nextProjectText = File.ReadAllText(nextProjectPath);
        string oldStatusPath = Path.Combine(oldRoot, "Cache", "mcp-server.json");
        string nextStatusPath = Path.Combine(nextRoot, "Cache", "mcp-server.json");
        Directory.CreateDirectory(nextStatusPath);

        string oldScriptsRoot = Path.Combine(oldRoot, "Scripts");
        using var scripting = new ScriptingModule(oldScriptsRoot);
        using var original = scripting.PrepareProject(oldRoot);
        SceneModel oldScene = original.LoadScene(oldScenePath);
        original.Commit();
        original.FinalizeChange();
        ScriptBehaviour oldInstance = ScriptInstance(oldScene);

        using var candidate = ProjectSwitchPreparation.Prepare(nextProjectPath, scripting);
        ScriptBehaviour nextInstance = ScriptInstance(candidate.Scene);
        Assert.Equal("Candidate", (string?)nextInstance.GetType().GetProperty("Origin")!.GetValue(nextInstance));

        using var device = new NullDevice();
        using var oldAssets = new AssetDatabase(device, oldRoot);
        using var nextAssets = new AssetDatabase(device, nextRoot);
        Func<string, Mesh> oldResolver = oldAssets.LoadMesh;
        Func<string, Mesh> nextResolver = nextAssets.LoadMesh;
        var rhi = new RhiModule(new NullRHIFactory());
        string shaderDirectory = FindShaderDirectory();
        var renderer = new RendererModule(rhi, shaderDirectory) { MeshResolver = oldResolver };
        var editor = new EditorModule(rhi, renderer, shaderDirectory, oldRoot, Path.Combine(_root, "Layout.ini"))
        {
            ModelAssets = oldAssets,
            MaterialStore = oldAssets.Materials,
            ScriptRuntime = scripting,
        };
        try
        {
            int port = FreePort();
            editor.CreateMcp(port);
            editor.AttachScene(oldScene, oldScenePath);
            var document = editor.Context!.Document;
            GameObject selection = Assert.Single(oldScene.RootObjects);
            document.Select(selection);
            document.Execute(new PropertyCommand<string>("Rename scene", nameof(oldScene.Name),
                () => oldScene.Name, name => oldScene.Name = name, "Original draft"));
            renderer.Exposure = 1.75f;
            string oldStatus = File.ReadAllText(oldStatusPath);

            List<bool> serviceTransitions = [];
            void ConfigureServices(ProjectSwitchTransaction transaction) => transaction.Step(
                () => { renderer.MeshResolver = nextResolver; serviceTransitions.Add(true); },
                () => { renderer.MeshResolver = oldResolver; serviceTransitions.Add(false); });

            List<(string Path, Exception? Error)> attempts = [];
            editor.ProjectOpenRequested += path => attempts.Add((path,
                Record.Exception(() => editor.SwitchProject(candidate, nextAssets, ConfigureServices))));

            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri($"http://127.0.0.1:{port}/mcp/"),
                Timeout = Timeout,
            };
            InitializeSession(client);
            Task<McpSceneInfo> admitted = GetSceneInfoAsync(client);
            var queue = Field<ICollection>(Field<EditorMcpBridge>(editor, "_mcpBridge"), "_queue");
            Assert.True(SpinWait.SpinUntil(() => queue.Count > 0, Timeout), "MCP tool was not queued on the editor.");

            editor.RequestProjectOpen(nextProjectPath);
            Assert.Empty(attempts);
            editor.ProcessProjectOpenRequest();
            Assert.Empty(attempts);
            AssertSceneInfo(PumpEditor(editor, admitted), "Original draft", oldScenePath, oldRoot, dirty: true);

            editor.ProcessProjectOpenRequest();
            editor.ProcessProjectOpenRequest();
            var (path, failure) = Assert.Single(attempts);
            Assert.Equal(nextProjectPath, path);
            Assert.True(failure is IOException or UnauthorizedAccessException, $"Expected an MCP status file error; got {failure}.");
            Assert.Equal(new[] { true, false }, serviceTransitions);
            Assert.Same(oldScene, editor.ActiveScene);
            Assert.Same(document, editor.Context!.Document);
            Assert.Equal(oldScenePath, document.Path);
            Assert.Same(selection, document.SelectedObject);
            Assert.True(document.IsDirty);
            Assert.Equal("Rename scene", document.History.UndoName);
            Assert.True(document.Undo());
            Assert.Equal("Original", oldScene.Name);
            Assert.False(document.IsDirty);
            Assert.True(document.Redo());
            Assert.Same(oldAssets, editor.ModelAssets);
            Assert.Same(oldAssets, editor.Context!.ModelAssets);
            Assert.Equal(oldScenePath, oldAssets.ResolvePath("Original.scene"));
            Assert.Same(oldResolver, renderer.MeshResolver);
            Assert.Same(oldInstance, ScriptInstance(document.Scene));
            Assert.Same(oldInstance.GetType(), Assert.Single(scripting.Scripts).BehaviourType);
            Assert.Equal(oldScriptsRoot, scripting.ScriptsRoot);
            Assert.Equal(1.75f, renderer.Exposure);
            Assert.Equal(new[] { "Default", "Original" }, PhysicsLayers.Names);
            Assert.Equal(oldProjectText, File.ReadAllText(oldProjectPath));
            Assert.Equal(nextProjectText, File.ReadAllText(nextProjectPath));
            Assert.Equal(oldStatus, File.ReadAllText(oldStatusPath));
            Assert.True(Directory.Exists(nextStatusPath));
            Assert.Equal(1, Field<McpHub>(editor, "_mcp").Server.ClientCount);
            AssertSceneInfo(PumpEditor(editor, GetSceneInfoAsync(client)), "Original draft", oldScenePath, oldRoot, dirty: true);

            Directory.Delete(nextStatusPath);
            editor.RequestProjectOpen(nextProjectPath);
            editor.ProcessProjectOpenRequest();
            Assert.Equal(2, attempts.Count);
            Assert.Equal(nextProjectPath, attempts[1].Path);
            Assert.Null(attempts[1].Error);
            Assert.Equal(new[] { true, false, true }, serviceTransitions);
            var nextContext = editor.Context!;
            Assert.Same(candidate.Scene, editor.ActiveScene);
            Assert.Same(candidate.Scene, nextContext.Document.Scene);
            Assert.NotSame(document, nextContext.Document);
            Assert.Equal(nextScenePath, nextContext.Document.Path);
            Assert.Equal(Path.GetFileName(nextScenePath), ProjectSettings.Load(nextProjectPath).LastScene);
            Assert.Null(nextContext.Document.SelectedObject);
            Assert.False(nextContext.Document.IsDirty);
            Assert.False(nextContext.Document.History.CanUndo);
            Assert.Same(nextAssets, editor.ModelAssets);
            Assert.Same(nextAssets, nextContext.ModelAssets);
            Assert.Same(nextResolver, renderer.MeshResolver);
            Assert.Same(nextInstance, ScriptInstance(nextContext.Document.Scene));
            Assert.Same(nextInstance.GetType(), Assert.Single(scripting.Scripts).BehaviourType);
            Assert.Equal(Path.Combine(nextRoot, "Scripts"), scripting.ScriptsRoot);
            Assert.Equal(candidate.Settings.Exposure, renderer.Exposure);
            Assert.Equal(new[] { "Default", "Candidate" }, PhysicsLayers.Names);
            Assert.False(File.Exists(oldStatusPath));
            Assert.Equal(oldStatus, File.ReadAllText(nextStatusPath));
            Assert.Equal(1, Field<McpHub>(editor, "_mcp").Server.ClientCount);
            AssertSceneInfo(PumpEditor(editor, GetSceneInfoAsync(client)), "Candidate", nextScenePath, nextRoot, dirty: false);
        }
        finally
        {
            editor.Shutdown();
        }
    }

    private static string FindShaderDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "Samples", "Editor", "Shaders");
            if (File.Exists(Path.Combine(path, "PBR.slang")))
                return path;
        }
        throw new DirectoryNotFoundException("Editor shaders were not found.");
    }

    private static (string Project, string Scene) WriteProject(string root, string name, float exposure, string? lastScene = null)
    {
        string scripts = Path.Combine(root, "Scripts");
        Directory.CreateDirectory(scripts);
        string project = Path.Combine(root, name + ".project");
        string scene = Path.Combine(root, name + ".scene");
        File.WriteAllText(project, JsonSerializer.Serialize(new
        {
            Exposure = exposure,
            LastScene = lastScene ?? Path.GetFileName(scene),
            PhysicsLayers = new[] { "Default", name },
        }));
        File.WriteAllText(scene, $$"""
            {"version":2,"name":"{{name}}","objects":[{"name":"Actor","components":[{"type":"ProjectMarker"}]}]}
            """);
        File.WriteAllText(Path.Combine(scripts, "ProjectMarker.cs"), $$"""
            public sealed class ProjectMarker : ScriptBehaviour
            {
                public string Origin => "{{name}}";
            }
            """);
        return (project, scene);
    }

    private static ScriptBehaviour ScriptInstance(SceneModel scene) =>
        Assert.IsAssignableFrom<ScriptBehaviour>(Assert.Single(scene.AllComponents.OfType<Script>()).Instance);

    private static T Field<T>(object instance, string name) =>
        Assert.IsAssignableFrom<T>(instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(instance));

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void InitializeSession(HttpClient client)
    {
        const string header = "Mcp-Session-Id";
        using var request = new HttpRequestMessage(HttpMethod.Post, client.BaseAddress)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize"}""", Encoding.UTF8, "application/json"),
        };
        using var response = client.Send(request);
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Add(header, Assert.Single(response.Headers.GetValues(header)));
    }

    private static async Task<McpSceneInfo> GetSceneInfoAsync(HttpClient client)
    {
        using var request = new StringContent(
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"engine_info"}}""", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(client.BaseAddress, request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var result = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync().ConfigureAwait(false)).GetProperty("result");
        string text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.False(result.GetProperty("isError").GetBoolean(), text);
        return JsonSerializer.Deserialize<McpSceneInfo>(text, JsonSerializerOptions.Web)!;
    }

    private static McpSceneInfo PumpEditor(EditorModule editor, Task<McpSceneInfo> response)
    {
        Assert.True(SpinWait.SpinUntil(() =>
        {
            editor.Update(default);
            return response.IsCompleted;
        }, Timeout), "MCP tool did not finish while pumping the editor.");
        return response.GetAwaiter().GetResult();
    }

    private static void AssertSceneInfo(McpSceneInfo info, string name, string path, string root, bool dirty)
    {
        Assert.Equal(name, info.SceneName);
        Assert.Equal(path, info.ScenePath);
        Assert.Equal(root, info.ProjectRoot);
        Assert.Equal(dirty, info.Dirty);
    }

    public void Dispose()
    {
        PhysicsLayers.SetNames(_initialLayers);
        Directory.Delete(_root, recursive: true);
    }
}
