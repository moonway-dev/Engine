using System.Reflection;
using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class SettingsMenuTests
{
    [Fact]
    public void EscapeCrossfadesHudAndMenuAndReversesWithoutRecapturingCursor()
    {
        Engine.Scene.Scene scene = new("Settings menu tests");
        GameObject owner = scene.CreateObject("HUD");
        UIDocument document = owner.AddComponent<UIDocument>();
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, DocumentProxy>();
        DocumentProxy backend = (DocumentProxy)document.Backend;
        SettingsMenu menu = new() { Component = owner.AddComponent<Script>() };
        IWindow window = DispatchProxy.Create<IWindow, PlayerControllerTests.InputWindowProxy>();
        KeyboardState keyboard = new();
        ((PlayerControllerTests.InputWindowProxy)window).Keyboard = keyboard;
        Input.Window = window;
        Input.SetCursorLocked(true);
        IQualityBackend? previousQuality = Quality.Backend;
        Quality.Backend = new QualityTests.FakeBackend
        {
            RayTracingEnabled = true,
            RayTracingReflectionsEnabled = true,
            ShadowMode = QualityShadowMode.RayTraced,
            GiMode = QualityGiMode.RayTraced,
        };
        float previousDelta = Time.UnscaledDeltaTime;
        try
        {
            menu.OnStart();
            Tick(0.06f, escape: true);
            float openingOpacity = backend.Opacity["SettingsLayer"];
            Assert.InRange(openingOpacity, 0.1f, 0.2f);
            Assert.Equal(1f - openingOpacity, backend.Opacity["GameplayHud"], 5);
            Assert.True(backend.Visible["GameplayHud"]);
            Assert.True(backend.Visible["SettingsLayer"]);
            Assert.False(Input.IsCursorLocked);
            Assert.True(Input.CursorCaptureSuppressed);

            Tick(0.06f);
            Tick(0f, escape: true);
            Assert.Equal(0.5f, backend.Opacity["SettingsLayer"], 5);
            Tick(0.06f);
            Assert.Equal(openingOpacity, backend.Opacity["SettingsLayer"], 5);
            Tick(0f, escape: true);
            Assert.Equal(openingOpacity, backend.Opacity["SettingsLayer"], 5);
            Tick(0.24f);
            Assert.False(backend.Visible["GameplayHud"]);
            Assert.Equal(1f, backend.Opacity["SettingsLayer"]);

            const float scale = (600f - 32f) / 960f;
            backend.PointerX = 300f + (550f - 480f) * scale;
            backend.PointerY = 230f + (95f - 275f) * scale;
            typeof(MouseState).GetMethod("SetDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window.Mouse, [MouseButton.Left]);
            backend.PointerDown = true;
            Tick(0f);
            Assert.Equal("Exposure", backend.Text["Label0"]);
            Assert.True(backend.Visible["Range0"]);
            Assert.False(backend.Visible["Choice0"]);
            Assert.True(backend.Visible["Row5"]);
            Assert.False(backend.Visible["Row6"]);
            Assert.Equal("Exposure", backend.Text["DetailTitle"]);
            Assert.Contains("brightness", backend.Text["DetailText"]);
            Assert.False(Input.IsCursorLocked);
            Assert.True(Input.CursorCaptureSuppressed);
            typeof(MouseState).GetMethod("SetUp", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window.Mouse, [MouseButton.Left]);
            backend.PointerDown = false;

            typeof(KeyboardState).GetMethod("SetDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(keyboard, [KeyCode.Down]);
            Tick(0f);
            Assert.Equal("Virtualized geometry", backend.Text["DetailTitle"]);
            Assert.Equal("2 / 6", backend.Text["RowCounter"]);

            Click(80f, 95f);
            Assert.True(backend.Visible["Row2"]);
            Click(580f, 190f);
            Assert.False(Quality.RayTracingEnabled);
            Assert.False(backend.Visible["Row2"]);
            Click(180f, 95f);
            Assert.Equal("Cascaded", backend.Text["ChoiceValue0"]);
            Click(295f, 95f);
            Assert.Equal("SSGI", backend.Text["ChoiceValue0"]);
            Click(80f, 95f);
            Click(580f, 190f);
            Assert.True(Quality.RayTracingEnabled);
            Assert.True(Quality.RayTracingReflectionsEnabled);
            Click(180f, 95f);
            Assert.Equal("Ray traced", backend.Text["ChoiceValue0"]);
            Click(295f, 95f);
            Assert.Equal("Ray traced", backend.Text["ChoiceValue0"]);

            void Click(float x, float y)
            {
                backend.PointerX = 300f + (x - 480f) * scale;
                backend.PointerY = 230f + (y - 275f) * scale;
                typeof(MouseState).GetMethod("SetDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window.Mouse, [MouseButton.Left]);
                backend.PointerDown = true;
                Tick(0f);
                typeof(MouseState).GetMethod("SetUp", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window.Mouse, [MouseButton.Left]);
                backend.PointerDown = false;
                Tick(0f);
            }

            Tick(0.06f, escape: true);
            Assert.True(backend.Visible["GameplayHud"]);
            Assert.True(backend.Visible["SettingsLayer"]);
            Assert.Equal(openingOpacity, backend.Opacity["GameplayHud"], 5);
            Assert.False(Input.IsCursorLocked);
            Assert.True(Input.CursorCaptureSuppressed);
            Tick(0.24f);
            Assert.False(backend.Visible["SettingsLayer"]);
            Assert.Equal(1f, backend.Opacity["GameplayHud"]);
            Assert.True(Input.IsCursorLocked);
            Assert.False(Input.CursorCaptureSuppressed);
        }
        finally
        {
            menu.OnDisable();
            Quality.Backend = previousQuality;
            Time.UnscaledDeltaTime = previousDelta;
            Input.Window = null;
        }

        void Tick(float delta, bool escape = false)
        {
            Time.UnscaledDeltaTime = delta;
            typeof(KeyboardState).GetMethod(escape ? "SetDown" : "SetUp", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(keyboard, [KeyCode.Escape]);
            menu.OnUpdate();
            typeof(KeyboardState).GetMethod("EndFrame", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(keyboard, null);
        }
    }

    public class DocumentProxy : DispatchProxy
    {
        public Dictionary<string, float> Opacity { get; } = [];
        public Dictionary<string, bool> Visible { get; } = [];
        public Dictionary<string, string> Text { get; } = [];
        public float PointerX { get; set; }
        public float PointerY { get; set; }
        public bool PointerDown { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case nameof(IUIDocumentBackend.HasElement):
                case "get_HasPointer":
                    return true;
                case nameof(IUIDocumentBackend.GetActualWidth):
                    return 600f;
                case nameof(IUIDocumentBackend.GetActualHeight):
                    return 460f;
                case "get_PointerX":
                    return PointerX;
                case "get_PointerY":
                    return PointerY;
                case "get_PointerDown":
                    return PointerDown;
                case nameof(IUIDocumentBackend.SetText):
                    Text[(string)args![0]!] = (string)args[1]!;
                    break;
                case nameof(IUIDocumentBackend.SetOpacity):
                    Opacity[(string)args![0]!] = (float)args[1]!;
                    break;
                case nameof(IUIDocumentBackend.SetVisible):
                    Visible[(string)args![0]!] = (bool)args[1]!;
                    break;
            }
            return null;
        }
    }
}
