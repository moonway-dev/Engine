using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Engine.Scene;
using Engine.Scripting;
using SceneModel = Engine.Scene.Scene;

internal sealed class VehicleInput(InputActionAsset actions, string? overridesPath)
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly ConditionalWeakTable<SceneModel, Dictionary<string, VehicleInput>> Inputs = new();
    private static readonly VehicleInput Empty = new(InputActionAsset.Parse("{}"), null);

    public InputActionAsset Actions { get; } = actions;

    public static VehicleInput Get(SceneModel scene, AssetReference reference)
    {
        if (reference.IsEmpty)
            return Empty;
        var inputs = Inputs.GetValue(scene, _ => new Dictionary<string, VehicleInput>(PathComparer));
        if (inputs.TryGetValue(reference.Key, out VehicleInput? input))
            return input;
        string root = Path.GetFullPath(Application.DataPath);
        string path = Path.GetFullPath(reference.Key, root);
        if (!inputs.TryGetValue(path, out input))
        {
            string relativePath = Path.GetRelativePath(root, path).Replace('\\', '/');
            string key = OperatingSystem.IsWindows() ? relativePath.ToUpperInvariant() : relativePath;
            string fileName = PathComparer.Equals(relativePath, "Vehicle.actions") ? "InputOverrides.json"
                : $"InputOverrides.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))}.json";
            string overrides = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleVehicle", fileName);
            input = new VehicleInput(Load(path, overrides), overrides);
            inputs.Add(path, input);
        }
        inputs.TryAdd(reference.Key, input);
        return input;
    }

    public void Save()
    {
        if (overridesPath is null)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(overridesPath)!);
        string temporary = $"{overridesPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, Actions.SerializeOverrides());
            File.Move(temporary, overridesPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static InputActionAsset Load(string path, string overrides)
    {
        InputActionAsset actions = Input.LoadActions(path);
        try
        {
            if (File.Exists(overrides))
                actions.ApplyOverrides(File.ReadAllText(overrides));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning(nameof(VehicleInput), $"Could not load input bindings: {exception.Message}");
        }
        return actions;
    }
}
