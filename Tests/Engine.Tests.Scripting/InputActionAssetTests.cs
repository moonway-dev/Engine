using System.Reflection;
using Engine.Core;
using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class InputActionAssetTests
{
    [Fact]
    public void CarPrefabInstantiatesLocalHudWithRemappedReference()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        string project = Path.Combine(directory.FullName, "Projects", "SimpleVehicle");
        using ScriptingModule scripting = new(Path.Combine(project, "Scripts"));
        scripting.Initialize(ApplicationBuilder.Create().Build().Context);
        Assert.True(scripting.LastCompileSuccessful, string.Join(Environment.NewLine, scripting.LastErrors));
        var scene = new Engine.Scene.Scene("Prefab test");
        scene.ComponentRegistry.Register(() => new UIDocument(), "UI Document");
        scripting.AttachScene(scene);
        PrefabAsset prefab = PrefabAsset.FromJson(File.ReadAllText(Path.Combine(project, "Prefabs", "2015_mercedes-benz_g-class_g_63_amg.prefab")), "Prefabs/2015_mercedes-benz_g-class_g_63_amg.prefab");
        GameObject car = prefab.Instantiate(scene);
        Script controller = Assert.Single(car.Components.OfType<Script>(), script => script.Script == "LocalPlayerHud");
        object instance = Assert.IsAssignableFrom<ScriptBehaviour>(controller.Instance);
        GameObject hud = Assert.IsType<GameObject>(instance.GetType().GetField("Hud")!.GetValue(instance));
        Assert.Equal(hud.Id, Guid.Parse(SceneSerializer.CaptureProperties(controller, out _)!["Hud"].GetString()!));
        Assert.Same(car, hud.Parent);
        Assert.False(hud.Active);
        Assert.NotNull(hud.GetComponent<UIDocument>());
        Script hudController = Assert.Single(hud.Components.OfType<Script>(), script => script.Script == "HudController");
        object hudInstance = Assert.IsAssignableFrom<ScriptBehaviour>(hudController.Instance);
        Assert.Same(hud, hudInstance.GetType().GetField("Ui")!.GetValue(hudInstance));
        Assert.Equal(hud.Id, Guid.Parse(SceneSerializer.CaptureProperties(hudController, out _)!["Ui"].GetString()!));
        foreach (string name in new[] { "HudController", "SettingsMenu", "RadioController" })
            Assert.Contains(hud.Components.OfType<Script>(), script => script.Script == name && script.Instance is not null);

        string sceneJson = File.ReadAllText(Path.Combine(project, "Scenes", "SimpleVehicle.scene"));
        var level = SceneSerializer.FromJson(sceneJson, scene.ComponentRegistry);
        scripting.AttachScene(level);
        GameObject radio = Assert.IsType<GameObject>(level.FindByName("Radio"));
        Assert.NotNull(radio.GetComponent<NetworkIdentity>());
        Script radioManager = Assert.Single(radio.Components.OfType<Script>(), script => script.Script == "RadioManager");
        object radioInstance = Assert.IsAssignableFrom<ScriptBehaviour>(radioManager.Instance);
        var stations = Assert.IsAssignableFrom<System.Collections.ICollection>(radioInstance.GetType().GetField("Stations")!.GetValue(radioInstance));
        Assert.True(stations.Count > 0);
        Assert.Contains(radio.Components.OfType<Script>(), script => script.Script == "RadioNetwork" && script.Instance is not null);
        GameObject camera = Assert.Single(level.EnumerateHierarchy(), gameObject => gameObject.Tag == "Camera");
        Assert.Equal("ChaseCamera", camera.Name);
        Assert.DoesNotContain(level.EnumerateHierarchy(), gameObject => gameObject.Name == "HUD" && gameObject.Parent is null);
    }

    [Fact]
    public void RebindingChangesActiveControlsAndKeepsOtherDefaults()
    {
        var actions = InputActionAsset.Parse("""{"Drive":["W","Up"],"Zoom":["Mouse/ScrollY"],"Fire":["Mouse/Left"]}""");
        IWindow window = DispatchProxy.Create<IWindow, PlayerControllerTests.InputWindowProxy>();
        var proxy = (PlayerControllerTests.InputWindowProxy)window;
        KeyboardState keyboard = new();
        proxy.Keyboard = keyboard;
        IWindow? previous = Input.Window;
        Input.Window = window;
        try
        {
            Press(keyboard, KeyCode.W);
            Assert.True(actions.IsPressed("drive"));
            Assert.True(actions.TryRebind("Drive", 0, "I"));
            Assert.False(actions.IsDown("Drive"));
            Press(keyboard, KeyCode.I);
            Assert.True(actions.IsDown("Drive"));
            Press(proxy.Mouse, MouseButton.Left);
            Assert.True(actions.IsPressed("Fire"));
            Assert.Equal(new[] { "Mouse/ScrollY" }, actions.GetBindings("Zoom"));
            Assert.False(actions.TryRebind("Drive", 1, "Unknown"));

            var updated = InputActionAsset.Parse("""{"Drive":["W","O"]}""");
            updated.ApplyOverrides(actions.SerializeOverrides());
            Assert.Equal(new[] { "I", "O" }, updated.GetBindings("Drive"));
            updated.ResetBindings();
            Assert.Equal(new[] { "W", "O" }, updated.GetBindings("Drive"));
        }
        finally
        {
            Input.Window = previous;
        }
    }

    [Fact]
    public void SimpleVehicleScriptsCompileTogether()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        string scripts = Path.Combine(directory.FullName, "Projects", "SimpleVehicle", "Scripts");
        ScriptCompilationResult result = new ScriptCompiler().Compile(scripts);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        foreach (string name in new[] { "CarController", "ChaseCamera", "HudController", "RadioController", "SettingsMenu" })
        {
            ScriptTypeRegistration registration = Assert.Single(result.Scripts, script => script.BehaviourType.Name == name);
            FieldInfo field = Assert.IsAssignableFrom<FieldInfo>(Assert.Single(
                Engine.Editor.Inspection.ScriptComponentInspector.GetInstanceMembers(registration.BehaviourType),
                member => member.Name == nameof(CarController.InputActions)));
            Assert.Equal(typeof(AssetReference), field.FieldType);
            Assert.Equal("InputActions", field.GetCustomAttribute<InspectorAssetDropAttribute>()?.Kind);
        }
    }

    private static void Press<T>(object state, T control) =>
        state.GetType().GetMethod("SetDown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(state, [control]);
}
