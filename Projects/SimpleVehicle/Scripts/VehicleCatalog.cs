using Engine.Scene;
using Engine.Scripting;

internal static class VehicleCatalog
{
    internal const string DeLoreanUnlockKey = "Vehicle.DeLoreanUnlocked";
    internal const int UnlockSteps = 24;
    private sealed record Vehicle(string Name, string Prefab);

    private static readonly Vehicle[] Vehicles =
    [
        new("Mercedes", "Prefabs/Mercedes.prefab"),
        new("Audi RS6", "Prefabs/Audi_RS6.prefab"),
        new("Chevrolet Camaro", "Prefabs/Chevrolet_Camaro.prefab"),
        new("Lamborghini Urus", "Prefabs/Lamborghini_Urus.prefab"),
        new("DeLorean", "Prefabs/DeLorean.prefab"),
    ];

    internal static bool DeLoreanUnlocked => Preferences.GetBool(DeLoreanUnlockKey);
    internal static int AvailableCount => DeLoreanUnlocked ? Vehicles.Length : Vehicles.Length - 1;
    internal static string[] AvailableNames => Vehicles.Take(AvailableCount).Select(vehicle => vehicle.Name).ToArray();
    internal static int SelectedIndex
    {
        get
        {
            string selected = Preferences.GetString("Vehicle", Vehicles[0].Name);
            int index = Array.FindIndex(Vehicles, vehicle => vehicle.Name == selected);
            return index >= 0 && index < AvailableCount ? index : 0;
        }
    }

    internal static void Select(int index)
    {
        if (index >= 0 && index < AvailableCount)
            Preferences.SetString("Vehicle", Vehicles[index].Name);
    }

    internal static void Configure(NetworkManager network)
    {
        network.PlayerPrefab = new AssetReference(Vehicles[0].Prefab);
        network.PlayerPrefabVariants = Vehicles.Skip(1).Select(vehicle => new AssetReference(vehicle.Prefab)).ToArray();
        network.SelectedPlayerPrefab = SelectedIndex;
    }
}

internal sealed class VehicleSelection
{
    private int _rightSteps;

    internal void Reset() => _rightSteps = 0;

    internal void Step(int direction)
    {
        if (direction == 0)
            return;
        if (!VehicleCatalog.DeLoreanUnlocked)
        {
            _rightSteps = direction > 0 ? _rightSteps + 1 : 0;
            if (_rightSteps == VehicleCatalog.UnlockSteps)
            {
                Preferences.SetBool(VehicleCatalog.DeLoreanUnlockKey, true);
                VehicleCatalog.Select(VehicleCatalog.AvailableCount - 1);
                Reset();
                return;
            }
        }
        int count = VehicleCatalog.AvailableCount;
        VehicleCatalog.Select((VehicleCatalog.SelectedIndex + Math.Sign(direction) + count) % count);
    }
}
