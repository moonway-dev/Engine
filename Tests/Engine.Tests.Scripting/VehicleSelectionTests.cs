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

    [Fact]
    public void CatalogExposesCurrentVehiclesAndKeepsNetworkIndicesStable()
    {
        string[] names =
        [
            "1965 Mustang GT350",
            "1969 Charger R/T",
            "1993 BMW M3 E36",
            "2006 Renault Clio",
            "2009 Mercedes Zetros",
            "2014 Ferrari 458",
            "2014 MINI Cooper S",
            "2014 Porsche 911",
            "2015 Cadillac Escalade",
            "2015 Ford F-150",
            "2015 Mercedes G 63",
            "2016 Bugatti Chiron",
            "2017 Lamborghini Huracán",
            "2019 Mercedes C63 S",
            "2020 VW Polo / Jetta",
            "2021 Maybach S-Class",
            "2021 RAM 1500 TRX",
        ];
        Assert.Equal(names, VehicleCatalog.AvailableNames);
        Assert.Equal(0, VehicleCatalog.SelectedIndex);

        Scene.Scene scene = new("Vehicle catalog");
        NetworkManager network = scene.CreateObject("Network").AddComponent<NetworkManager>();
        VehicleCatalog.Configure(network);
        Assert.Equal("Prefabs/1965_ford_mustang_shelby_gt350.prefab", network.PlayerPrefab.Key);
        Assert.Equal(names.Length - 1, network.PlayerPrefabVariants.Length);
        for (int i = 0; i < names.Length; i++)
        {
            VehicleCatalog.Select(i);
            VehicleCatalog.Configure(network);
            Assert.Equal(i, VehicleCatalog.SelectedIndex);
            Assert.Equal(i, network.SelectedPlayerPrefab);
        }
        VehicleCatalog.Select(names.Length);
        Assert.Equal(names.Length - 1, VehicleCatalog.SelectedIndex);
        VehicleCatalog.Select(-1);
        Assert.Equal(names.Length - 1, VehicleCatalog.SelectedIndex);
        Preferences.SetString("Vehicle", "Unknown vehicle");
        Assert.Equal(0, VehicleCatalog.SelectedIndex);
    }

    [Fact]
    public void NetworkPrefabVariantsMatchTheCurrentCatalog()
    {
        Scene.Scene scene = new("Vehicle catalog");
        NetworkManager network = scene.CreateObject("Network").AddComponent<NetworkManager>();
        VehicleCatalog.Configure(network);
        Assert.Equal("Prefabs/1965_ford_mustang_shelby_gt350.prefab", network.PlayerPrefab.Key);
        Assert.Equal(new[]
        {
            "Prefabs/1969_dodge_charger_rt.prefab",
            "Prefabs/1993_bmw_m3_e36_coupe.prefab",
            "Prefabs/2006_renault_symbol_-_clio_sedan_-_thalia.prefab",
            "Prefabs/2009_mercedes-benz_zetros_1833_4x4.prefab",
            "Prefabs/2014_ferrari_458_speciale.prefab",
            "Prefabs/2014_mini_cooper_s_f56.prefab",
            "Prefabs/2014_porsche_911_turbo_991.prefab",
            "Prefabs/2015_cadillac_escalade_esv.prefab",
            "Prefabs/2015_ford_f-150_lariat_super_cab.prefab",
            "Prefabs/2015_mercedes-benz_g-class_g_63_amg.prefab",
            "Prefabs/2016_bugatti_chiron.prefab",
            "Prefabs/2017_lamborghini_huracan_lp580-2.prefab",
            "Prefabs/2019_mercedes-benz_c63_s_amg_coupe.prefab",
            "Prefabs/2020_volkswagen_polo__jetta_va3.prefab",
            "Prefabs/2021_mercedes-benz_s-class_maybach.prefab",
            "Prefabs/2021_ram_1500_trx.prefab",
        }, network.PlayerPrefabVariants.Select(reference => reference.Key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsKeyboardAndMouseSelectAndPersistCurrentVehicles(bool mouse)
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
            Assert.Equal("1965 Mustang GT350", view.Text["ChoiceValue1"]);
            Step(1);
            Assert.Equal("1969 Charger R/T", view.Text["ChoiceValue1"]);
            menu.Close();
            menu.Open();
            Tick();
            Assert.Equal("1969 Charger R/T", view.Text["ChoiceValue1"]);
            Step(-1);
            Assert.Equal("1965 Mustang GT350", view.Text["ChoiceValue1"]);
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
