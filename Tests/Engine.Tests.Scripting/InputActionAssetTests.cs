using System.Reflection;
using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class InputActionAssetTests
{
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
