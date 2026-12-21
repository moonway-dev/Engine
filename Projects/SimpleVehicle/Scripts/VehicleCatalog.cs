using Engine.Scene;
using Engine.Scripting;

internal static class VehicleCatalog
{
    private sealed record Vehicle(string Name, string Prefab);

    private static readonly Vehicle[] Vehicles =
    [
        new("1965 Mustang GT350", "Prefabs/1965_ford_mustang_shelby_gt350.prefab"),
        new("1969 Charger R/T", "Prefabs/1969_dodge_charger_rt.prefab"),
        new("1993 BMW M3 E36", "Prefabs/1993_bmw_m3_e36_coupe.prefab"),
        new("2006 Renault Clio", "Prefabs/2006_renault_symbol_-_clio_sedan_-_thalia.prefab"),
        new("2009 Mercedes Zetros", "Prefabs/2009_mercedes-benz_zetros_1833_4x4.prefab"),
        new("2014 Ferrari 458", "Prefabs/2014_ferrari_458_speciale.prefab"),
        new("2014 MINI Cooper S", "Prefabs/2014_mini_cooper_s_f56.prefab"),
        new("2014 Porsche 911", "Prefabs/2014_porsche_911_turbo_991.prefab"),
        new("2015 Cadillac Escalade", "Prefabs/2015_cadillac_escalade_esv.prefab"),
        new("2015 Ford F-150", "Prefabs/2015_ford_f-150_lariat_super_cab.prefab"),
        new("2015 Mercedes G 63", "Prefabs/2015_mercedes-benz_g-class_g_63_amg.prefab"),
        new("2016 Bugatti Chiron", "Prefabs/2016_bugatti_chiron.prefab"),
        new("2017 Lamborghini Huracán", "Prefabs/2017_lamborghini_huracan_lp580-2.prefab"),
        new("2019 Mercedes C63 S", "Prefabs/2019_mercedes-benz_c63_s_amg_coupe.prefab"),
        new("2020 VW Polo / Jetta", "Prefabs/2020_volkswagen_polo__jetta_va3.prefab"),
        new("2021 Maybach S-Class", "Prefabs/2021_mercedes-benz_s-class_maybach.prefab"),
        new("2021 RAM 1500 TRX", "Prefabs/2021_ram_1500_trx.prefab"),
    ];

    internal static string[] AvailableNames => Vehicles.Select(vehicle => vehicle.Name).ToArray();
    internal static int SelectedIndex
    {
        get
        {
            string selected = Preferences.GetString("Vehicle", Vehicles[0].Name);
            int index = Array.FindIndex(Vehicles, vehicle => vehicle.Name == selected);
            return index >= 0 ? index : 0;
        }
    }

    internal static void Select(int index)
    {
        if (index >= 0 && index < Vehicles.Length)
            Preferences.SetString("Vehicle", Vehicles[index].Name);
    }

    internal static void Configure(NetworkManager network)
    {
        network.PlayerPrefab = new AssetReference(Vehicles[0].Prefab);
        network.PlayerPrefabVariants = Vehicles.Skip(1).Select(vehicle => new AssetReference(vehicle.Prefab)).ToArray();
        network.SelectedPlayerPrefab = SelectedIndex;
    }
}
