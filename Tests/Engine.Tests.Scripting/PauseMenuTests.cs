using System.Reflection;
using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class PauseMenuTests
{
    [Fact]
    public void SettingsAndRadioDoNotChangePauseHudVisibility()
    {
        var scene = new Engine.Scene.Scene();
        var owner = scene.CreateObject("HUD");
        var document = owner.AddComponent<UIDocument>();
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, SettingsMenuTests.DocumentProxy>();
        var backend = (SettingsMenuTests.DocumentProxy)document.Backend;
        var settingsScript = owner.AddComponent<Script>();
        var settings = new SettingsMenu { Component = settingsScript, InputActions = "Vehicle.actions", ToggleWithMenuAction = false };
        typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(settingsScript, settings);
        var menu = new PauseMenu { Component = owner.AddComponent<Script>(), InputActions = "Vehicle.actions" };
        var radio = new RadioController { Component = owner.AddComponent<Script>(), InputActions = "Vehicle.actions" };
        var previousWindow = Input.Window;
        var previousDelta = Time.UnscaledDeltaTime;
        var previousProjectPath = Application.ProjectPath;
        var previousSuppressed = Input.CursorCaptureSuppressed;
        Input.Window = DispatchProxy.Create<IWindow, PlayerControllerTests.InputWindowProxy>();
        Application.ProjectPath = () => AppContext.BaseDirectory;
        try
        {
            settings.OnStart();
            menu.OnStart();
            radio.OnStart();
            typeof(PauseMenu).GetMethod("SetOpen", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [true]);
            Time.UnscaledDeltaTime = 0.24f;
            typeof(PauseMenu).GetMethod("Animate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [document]);
            Assert.Equal(0f, backend.Opacity["GameplayLayer"]);
            settings.Open();
            typeof(SettingsMenu).GetMethod("Animate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(settings, [document]);
            menu.OnUpdate();
            Assert.Equal(0f, backend.Opacity["GameplayLayer"]);
            Assert.Equal(1f, backend.Opacity["SettingsLayer"]);
            Assert.True(backend.Visible["PauseLayer"]);
            Assert.False(backend.Opacity.ContainsKey("GameplayHud"));
            radio.OnDisable();
            Assert.True(backend.Visible["PauseLayer"]);
            Assert.Equal(1f, backend.Opacity["SettingsLayer"]);
            Assert.Equal(0f, backend.Opacity["GameplayLayer"]);
            Assert.Equal(1f, backend.Opacity["GameplayHud"]);
            settings.Close();
            typeof(SettingsMenu).GetMethod("Animate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(settings, [document]);
            menu.OnUpdate();
            Assert.True(backend.Visible["PauseLayer"]);
            Assert.Equal(0f, backend.Opacity["GameplayLayer"]);
            typeof(PauseMenu).GetMethod("SetOpen", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [false]);
            typeof(PauseMenu).GetMethod("Animate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [document]);
            Assert.Equal(1f, backend.Opacity["GameplayLayer"]);
        }
        finally
        {
            settings.OnDisable();
            menu.OnDisable();
            Input.Window = previousWindow;
            Input.CursorCaptureSuppressed = previousSuppressed;
            Time.UnscaledDeltaTime = previousDelta;
            Application.ProjectPath = previousProjectPath;
        }
    }

    [Fact]
    public void PauseFadesHudAndRestoresCursorAfterClosing()
    {
        var scene = new Engine.Scene.Scene();
        var owner = scene.CreateObject("HUD");
        var document = owner.AddComponent<UIDocument>();
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, SettingsMenuTests.DocumentProxy>();
        var backend = (SettingsMenuTests.DocumentProxy)document.Backend;
        var menu = new PauseMenu { Component = owner.AddComponent<Script>() };
        var previousWindow = Input.Window;
        var previousDelta = Time.UnscaledDeltaTime;
        var previousSuppressed = Input.CursorCaptureSuppressed;
        Input.Window = DispatchProxy.Create<IWindow, PlayerControllerTests.InputWindowProxy>();
        Input.CursorCaptureSuppressed = false;
        Input.SetCursorLocked(true);
        try
        {
            menu.OnStart();
            typeof(PauseMenu).GetMethod("SetOpen", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [true]);
            Time.UnscaledDeltaTime = 0.12f;
            typeof(PauseMenu).GetMethod("Animate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [document]);
            Assert.Equal(0.5f, backend.Opacity["PauseLayer"], 5);
            Assert.Equal(0.5f, backend.Opacity["GameplayLayer"], 5);
            Assert.Equal(0.5f, backend.Opacity["RadioContainer"], 5);
            Assert.True(Input.CursorCaptureSuppressed);
            typeof(PauseMenu).GetMethod("SetOpen", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [false]);
            Assert.True(Input.CursorCaptureSuppressed);
            typeof(PauseMenu).GetMethod("Animate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [document]);
            Assert.False(backend.Visible["PauseLayer"]);
            Assert.Equal(1f, backend.Opacity["GameplayLayer"]);
            Assert.Equal(1f, backend.Opacity["RadioContainer"]);
            Assert.False(Input.CursorCaptureSuppressed);
            Assert.True(Input.IsCursorLocked);
        }
        finally
        {
            menu.OnDisable();
            Input.Window = previousWindow;
            Input.CursorCaptureSuppressed = previousSuppressed;
            Time.UnscaledDeltaTime = previousDelta;
        }
    }
}
