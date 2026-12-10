using System.Reflection;
using System.Text.Json;
using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class SettingsMenuTests
{
    [Fact]
    public void TemporalTabShowsOnlySupportedSettingsAndWritesQuality()
    {
        Engine.Scene.Scene scene = new("Temporal settings tests");
        GameObject owner = scene.CreateObject("HUD");
        UIDocument document = owner.AddComponent<UIDocument>();
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, DocumentProxy>();
        DocumentProxy view = (DocumentProxy)document.Backend;
        SettingsMenu menu = new() { Component = owner.AddComponent<Script>() };
        IQualityBackend? previous = Quality.Backend;
        QualityTests.FakeBackend quality = new()
        {
            TemporalSupport = new(true, string.Empty, "NVIDIA DLSS", false),
        };
        Quality.Backend = quality;
        try
        {
            menu.OnStart();
            typeof(SettingsMenu).GetMethod("SelectCategory", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(menu, [document, 3]);
            Assert.Equal("Upscaling", view.Text["ActiveCategoryLabel"]);
            Assert.Equal("Upscaler", view.Text["Label0"]);
            Assert.Equal("Upscale preset", view.Text["Label1"]);
            Assert.Equal("Frame Generation", view.Text["Label2"]);
            Assert.False(view.Visible["Row3"]);

            typeof(SettingsMenu).GetMethod("SetValue", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(menu, [0, 1f]);
            Assert.Equal(QualityUpscaler.Dlss, quality.Temporal.Upscaler);
            Assert.Equal("DLSS", view.Text["ChoiceValue0"]);
            Assert.Equal("Ray Reconstruction", view.Text["Label3"]);

            typeof(SettingsMenu).GetMethod("SelectRow", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(menu, [document, 2]);
            Assert.Equal("Only rendered frames are presented.", view.Text["DetailText"]);
        }
        finally
        {
            Quality.Backend = previous;
        }
    }

    [Fact]
    public void TemporalTabHidesFrameGenerationWithoutDirect3D12Support()
    {
        Engine.Scene.Scene scene = new("Temporal settings tests");
        GameObject owner = scene.CreateObject("HUD");
        UIDocument document = owner.AddComponent<UIDocument>();
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, DocumentProxy>();
        DocumentProxy view = (DocumentProxy)document.Backend;
        SettingsMenu menu = new() { Component = owner.AddComponent<Script>() };
        IQualityBackend? previous = Quality.Backend;
        QualityTests.FakeBackend quality = new()
        {
            TemporalSupport = new(true, string.Empty, "NVIDIA DLSS", false),
            SupportByFeature = new()
            {
                [QualityTemporalFeature.FsrFrameGeneration] = new(false, "Frame Generation requires the Direct3D 12 backend.", null),
                [QualityTemporalFeature.DlssFrameGeneration] = new(false, "Frame Generation requires the Direct3D 12 backend.", null),
            },
        };
        Quality.Backend = quality;
        try
        {
            menu.OnStart();
            typeof(SettingsMenu).GetMethod("SelectCategory", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(menu, [document, 3]);
            Assert.Equal("Upscaler", view.Text["Label0"]);
            Assert.Equal("Upscale preset", view.Text["Label1"]);
            Assert.False(view.Visible["Row2"]);
            Assert.DoesNotContain("Frame Generation", view.Text.Values);
            Assert.Equal(QualityFrameGeneration.Off, quality.Temporal.FrameGeneration);
        }
        finally
        {
            Quality.Backend = previous;
        }
    }

    [Fact]
    public void EscapeCrossfadesHudAndMenuAndReversesWithoutRecapturingCursor()
    {
        Engine.Scene.Scene scene = new("Settings menu tests");
        GameObject owner = scene.CreateObject("HUD");
        UIDocument document = owner.AddComponent<UIDocument>();
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, DocumentProxy>();
        DocumentProxy backend = (DocumentProxy)document.Backend;
        SettingsMenu menu = new() { Component = owner.AddComponent<Script>(), InputActions = new("Custom.actions") };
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
            VirtualizedGeometryEnabled = true,
        };
        float previousDelta = Time.UnscaledDeltaTime;
        var previousProjectPath = Application.ProjectPath;
        string projectRoot = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string actionsPath = Path.Combine(AppContext.BaseDirectory, "Vehicle.actions");
            var actions = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(actionsPath))!;
            actions["Drive.Handbrake"] = ["Space", "H", "J", "K"];
            File.WriteAllText(Path.Combine(projectRoot, menu.InputActions.Key), InputActionAsset.Serialize(actions));
            Application.ProjectPath = () => projectRoot;
            menu.OnStart();
            VehicleInput input = VehicleInput.Get(scene, menu.InputActions);
            Assert.Same(input, VehicleInput.Get(scene, new AssetReference("./" + menu.InputActions.Key)));
            input.Actions.ResetBindings();
            Tick(0.06f, escape: true);
            float openingOpacity = backend.Opacity["SettingsLayer"];
            Assert.InRange(openingOpacity, 0.1f, 0.2f);
            Assert.False(backend.Opacity.ContainsKey("MenuBackground"));
            Assert.False(backend.Visible.ContainsKey("MenuBackground"));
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
            Assert.False(backend.Visible.ContainsKey("MenuBackground"));
            Assert.Equal(1f, backend.Opacity["SettingsLayer"]);

            const float scale = (600f - 32f) / 960f;
            backend.PointerX = 300f + (43f - 480f) * scale;
            backend.PointerY = 230f + (125f - 275f) * scale;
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

            Click(180f, 95f);
            Assert.Equal("Audio", backend.Text["ActiveCategoryLabel"]);
            Assert.Equal("Master volume", backend.Text["Label0"]);
            Click(295f, 95f);
            Assert.Equal("Input", backend.Text["ActiveCategoryLabel"]);
            Assert.Equal("W", backend.BindingRows[0].Value);
            Assert.Equal(10, backend.BindingRows.Length);
            Assert.Equal("H", backend.BindingRows[9].Value);
            Assert.False(backend.Visible["Row0"]);
            Click(173f, 125f);
            Assert.Equal(new[] { "J", "K" }, backend.BindingRows.Select(row => row.Value));
            Assert.Equal("1 / 2", backend.Text["RowCounter"]);
            Click(43f, 125f);
            Assert.Equal("W", backend.BindingRows[0].Value);
            Click(500f, 150f);
            Assert.StartsWith("Press a control", backend.BindingRows[0].Value);
            Tick(0f, escape: true);
            Assert.Equal("W", backend.BindingRows[0].Value);
            Assert.Equal(1f, backend.Opacity["SettingsLayer"]);
            Tick(0f);

            Click(80f, 95f);
            Assert.True(backend.Visible["Row2"]);
            Click(580f, 190f);
            Assert.False(Quality.RayTracingEnabled);
            Assert.False(backend.Visible["Row2"]);
            Click(173f, 125f);
            Assert.Equal("Cascaded", backend.Text["ChoiceValue0"]);
            Click(173f, 125f);
            Assert.Equal("SSGI", backend.Text["ChoiceValue0"]);
            Assert.True(backend.Visible["Row1"]);
            Click(405f, 154f);
            Assert.Equal("Off", backend.Text["ChoiceValue0"]);
            Assert.False(backend.Visible["Row1"]);
            Assert.False(backend.Visible["Row2"]);
            Click(585f, 154f);
            Assert.Equal("SSGI", backend.Text["ChoiceValue0"]);

            ((QualityTests.FakeBackend)Quality.Backend!).IsRayTracingAvailable = false;
            Click(180f, 95f);
            Click(80f, 95f);
            Assert.False(backend.Visible["Row1"]);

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
            Assert.False(backend.Visible.ContainsKey("MenuBackground"));
            Assert.True(backend.Visible["SettingsLayer"]);
            Assert.False(backend.Opacity.ContainsKey("MenuBackground"));
            Assert.False(Input.IsCursorLocked);
            Assert.True(Input.CursorCaptureSuppressed);
            Tick(0.24f);
            Assert.False(backend.Visible["SettingsLayer"]);
            Assert.False(backend.Opacity.ContainsKey("MenuBackground"));
            Assert.True(Input.IsCursorLocked);
            Assert.False(Input.CursorCaptureSuppressed);
        }
        finally
        {
            menu.OnDisable();
            Quality.Backend = previousQuality;
            Time.UnscaledDeltaTime = previousDelta;
            Input.Window = null;
            Application.ProjectPath = previousProjectPath;
            Directory.Delete(projectRoot, true);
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
        internal SettingsMenu.BindingRow[] BindingRows { get; private set; } = [];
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
                    return (string)args![0]! == "SectionTitle" ? 100f : 600f;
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
                case nameof(IUIDocumentBackend.SetItemsSource):
                    BindingRows = (SettingsMenu.BindingRow[]?)args![1] ?? [];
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
