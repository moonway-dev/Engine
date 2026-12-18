using System.Reflection;
using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class VehicleSelectionTests : IDisposable
{
    private readonly string _gameName = Application.GameName;

    public VehicleSelectionTests()
    {
        Application.GameName = "VehicleSelectionTests_" + Guid.NewGuid().ToString("N");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TwentyFourRightStepsUnlockFromEveryStartingVehicle(int start)
    {
        VehicleCatalog.Select(start);
        VehicleSelection selection = new();
        for (int step = 1; step < 24; step++)
        {
            selection.Step(1);
            Assert.False(VehicleCatalog.DeLoreanUnlocked);
            Assert.Equal(4, VehicleCatalog.AvailableCount);
            Assert.Equal((start + step) % 4, VehicleCatalog.SelectedIndex);
        }
        selection.Step(1);
        Assert.True(Preferences.GetBool(VehicleCatalog.DeLoreanUnlockKey));
        Assert.Equal("DeLorean", Preferences.GetString("Vehicle"));
        Assert.Equal(4, VehicleCatalog.SelectedIndex);
        Assert.Equal(5, VehicleCatalog.AvailableCount);
        new VehicleSelection().Step(1);
        Assert.Equal(0, VehicleCatalog.SelectedIndex);
        selection.Step(-1);
        Assert.Equal(4, VehicleCatalog.SelectedIndex);
    }

    [Fact]
    public void LeftAndResetDiscardTheEntireUnfinishedSequence()
    {
        VehicleSelection selection = new();
        for (int i = 0; i < 23; i++) selection.Step(1);
        selection.Step(-1);
        selection.Step(1);
        Assert.False(VehicleCatalog.DeLoreanUnlocked);
        for (int i = 0; i < 22; i++) selection.Step(1);
        selection.Reset();
        for (int i = 0; i < 23; i++) selection.Step(1);
        Assert.False(VehicleCatalog.DeLoreanUnlocked);
        selection.Step(1);
        Assert.True(VehicleCatalog.DeLoreanUnlocked);
    }

    [Fact]
    public void SavedSecretNameCannotBypassUnlockAndNetworkIndicesStayStable()
    {
        Preferences.SetString("Vehicle", "DeLorean");
        Assert.Equal(0, VehicleCatalog.SelectedIndex);
        VehicleCatalog.Select(4);
        Assert.Equal(0, VehicleCatalog.SelectedIndex);
        Scene.Scene scene = new("Vehicle catalog");
        NetworkManager network = scene.CreateObject("Network").AddComponent<NetworkManager>();
        VehicleCatalog.Configure(network);
        Assert.Equal("Prefabs/Mercedes.prefab", network.PlayerPrefab.Key);
        Assert.Equal(new[] { "Prefabs/Audi_RS6.prefab", "Prefabs/Chevrolet_Camaro.prefab", "Prefabs/Lamborghini_Urus.prefab", "Prefabs/DeLorean.prefab" },
            network.PlayerPrefabVariants.Select(reference => reference.Key));
        Assert.Equal(0, network.SelectedPlayerPrefab);
        for (int i = 0; i < 4; i++)
        {
            VehicleCatalog.Select(i);
            VehicleCatalog.Configure(network);
            Assert.Equal(i, network.SelectedPlayerPrefab);
        }
        Preferences.SetBool(VehicleCatalog.DeLoreanUnlockKey, true);
        VehicleCatalog.Select(4);
        VehicleCatalog.Configure(network);
        Assert.Equal(4, network.SelectedPlayerPrefab);
        Preferences.SetString("Vehicle", "Unknown vehicle");
        Assert.Equal(0, VehicleCatalog.SelectedIndex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsKeyboardAndMouseShareProgressAndClosingResetsIt(bool mouse)
    {
        Scene.Scene scene = new("Vehicle settings");
        GameObject owner = scene.CreateObject("HUD");
        UIDocument document = owner.AddComponent<UIDocument>();
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, SettingsMenuTests.DocumentProxy>();
        var view = (SettingsMenuTests.DocumentProxy)document.Backend;
        SettingsMenu menu = new() { Component = owner.AddComponent<Script>(), InputActions = new("Vehicle.actions") };
        IWindow? previousWindow = Input.Window;
        IQualityBackend? previousQuality = Quality.Backend;
        float previousDelta = Time.UnscaledDeltaTime;
        IWindow window = DispatchProxy.Create<IWindow, PlayerControllerTests.InputWindowProxy>();
        KeyboardState keyboard = new();
        ((PlayerControllerTests.InputWindowProxy)window).Keyboard = keyboard;
        Input.Window = window;
        Quality.Backend = new QualityTests.FakeBackend();
        try
        {
            menu.OnStart();
            menu.Open();
            Tick();
            typeof(SettingsMenu).GetMethod("SelectCategory", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [document, 4]);
            typeof(SettingsMenu).GetMethod("SelectRow", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, [document, 1]);
            for (int i = 0; i < 23; i++) Step(1);
            Assert.False(VehicleCatalog.DeLoreanUnlocked);
            menu.Close();
            menu.Open();
            Tick();
            Step(1);
            Assert.False(VehicleCatalog.DeLoreanUnlocked);
            Step(-1);
            for (int i = 0; i < 23; i++) Step(1);
            Assert.False(VehicleCatalog.DeLoreanUnlocked);
            Step(1);
            Assert.True(VehicleCatalog.DeLoreanUnlocked);
            Assert.Equal("DeLorean", view.Text["ChoiceValue1"]);
            menu.Close();
            menu.Open();
            Tick();
            Assert.Equal("DeLorean", view.Text["ChoiceValue1"]);
            Step(1);
            Assert.Equal("Mercedes", view.Text["ChoiceValue1"]);
            Step(-1);
            Assert.Equal("DeLorean", view.Text["ChoiceValue1"]);
        }
        finally
        {
            menu.OnDisable();
            Input.Window = previousWindow;
            Quality.Backend = previousQuality;
            Time.UnscaledDeltaTime = previousDelta;
        }

        void Tick()
        {
            Time.UnscaledDeltaTime = 0.24f;
            menu.OnUpdate();
            typeof(KeyboardState).GetMethod("EndFrame", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(keyboard, null);
        }

        void Step(int direction)
        {
            if (mouse)
            {
                const float scale = (600f - 32f) / 960f;
                view.PointerX = 300f + ((direction > 0 ? 585f : 405f) - 480f) * scale;
                view.PointerY = 230f + (190f - 275f) * scale;
                typeof(MouseState).GetMethod("SetDown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.Mouse, [MouseButton.Left]);
                Tick();
                typeof(MouseState).GetMethod("SetUp", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.Mouse, [MouseButton.Left]);
                Tick();
            }
            else
            {
                KeyCode key = direction > 0 ? KeyCode.Right : KeyCode.Left;
                typeof(KeyboardState).GetMethod("SetDown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(keyboard, [key]);
                Tick();
                typeof(KeyboardState).GetMethod("SetUp", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(keyboard, [key]);
                Tick();
            }
        }
    }

    public void Dispose()
    {
        Preferences.DeleteAll();
        Application.GameName = _gameName;
    }
}
