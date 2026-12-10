using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.Platform;

namespace Engine.Scripting;

public sealed partial class InputActionAsset
{
    private enum Source { Key, MouseButton, MouseX, MouseY, ScrollX, ScrollY }

    private readonly record struct Binding(string Name, Source Source, int Code = 0)
    {
        public float Read() => Source switch
        {
            Source.Key => Input.IsKeyDown((KeyCode)Code) ? 1f : 0f,
            Source.MouseButton => Input.IsMouseDown((MouseButton)Code) ? 1f : 0f,
            Source.MouseX => Input.MouseDelta.X,
            Source.MouseY => Input.MouseDelta.Y,
            Source.ScrollX => Input.ScrollDelta.X,
            Source.ScrollY => Input.ScrollDelta.Y,
            _ => 0f,
        };

        public bool Pressed() => Source switch
        {
            Source.Key => Input.IsKeyPressed((KeyCode)Code),
            Source.MouseButton => Input.IsMousePressed((MouseButton)Code),
            _ => false,
        };

        public bool Released() => Source switch
        {
            Source.Key => Input.IsKeyReleased((KeyCode)Code),
            Source.MouseButton => Input.IsMouseReleased((MouseButton)Code),
            _ => false,
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [JsonSerializable(typeof(Dictionary<string, string[]>))]
    [JsonSerializable(typeof(Dictionary<string, Dictionary<int, string>>))]
    private sealed partial class InputActionJsonContext : JsonSerializerContext;
    private readonly Dictionary<string, Binding[]> _defaults;
    private readonly Dictionary<string, Binding[]> _bindings;

    private InputActionAsset(Dictionary<string, Binding[]> defaults)
    {
        _defaults = defaults;
        _bindings = new(defaults, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<string> ActionNames => _bindings.Keys;

    public static InputActionAsset Load(string path) =>
        Parse(VirtualFileSystem.ReadAllText(Path.GetFullPath(path, Path.GetFullPath(Application.DataPath))));

    public static InputActionAsset Parse(string json)
    {
        var actions = new Dictionary<string, Binding[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, controls) in ReadJson(json))
        {
            if (string.IsNullOrWhiteSpace(name) || controls is null || !actions.TryAdd(name, controls.Select(ParseBinding).ToArray()))
                throw new JsonException($"Invalid or duplicate input action '{name}'.");
        }
        return new InputActionAsset(actions);
    }

    public string[] GetBindings(string action) =>
        _bindings.TryGetValue(action, out var bindings) ? bindings.Select(binding => binding.Name).ToArray() : [];

    public bool TryRebind(string action, int index, string control)
    {
        if (!_bindings.TryGetValue(action, out var current) || (uint)index >= (uint)current.Length
            || !TryParseBinding(control, out Binding next))
            return false;
        Binding[] bindings = (Binding[])current.Clone();
        int duplicate = Array.IndexOf(bindings, next);
        if (duplicate >= 0)
            bindings[duplicate] = bindings[index];
        bindings[index] = next;
        _bindings[action] = bindings;
        return true;
    }

    public void ResetBindings()
    {
        foreach (var (name, bindings) in _defaults)
            _bindings[name] = bindings;
    }

    public float ReadValue(string action)
    {
        float value = 0f;
        if (_bindings.TryGetValue(action, out var bindings))
        {
            foreach (Binding binding in bindings)
            {
                float current = binding.Read();
                if (MathF.Abs(current) > MathF.Abs(value))
                    value = current;
            }
        }
        return value;
    }

    public bool IsDown(string action) =>
        _bindings.TryGetValue(action, out var bindings) && bindings.Any(binding => binding.Read() != 0f);

    public bool IsDown(string action, int index) =>
        _bindings.TryGetValue(action, out var bindings) && (uint)index < (uint)bindings.Length && bindings[index].Read() != 0f;

    public bool IsPressed(string action) =>
        _bindings.TryGetValue(action, out var bindings) && bindings.Any(binding => binding.Pressed());

    public bool IsReleased(string action) =>
        _bindings.TryGetValue(action, out var bindings) && bindings.Any(binding => binding.Released());

    public string SerializeOverrides()
    {
        var overrides = new Dictionary<string, Dictionary<int, string>>();
        foreach (var (name, bindings) in _bindings)
        {
            Binding[] defaults = _defaults[name];
            for (int index = 0; index < bindings.Length; index++)
            {
                if (bindings[index] == defaults[index])
                    continue;
                if (!overrides.TryGetValue(name, out var controls))
                    overrides[name] = controls = [];
                controls[index] = bindings[index].Name;
            }
        }
        return JsonSerializer.Serialize(overrides, InputActionJsonContext.Default.DictionaryStringDictionaryInt32String);
    }

    public void ApplyOverrides(string json)
    {
        var overrides = JsonSerializer.Deserialize(json, InputActionJsonContext.Default.DictionaryStringDictionaryInt32String)
            ?? throw new JsonException("Invalid input binding overrides.");
        ResetBindings();
        foreach (var (name, controls) in overrides)
        {
            if (controls is null || !_defaults.TryGetValue(name, out var defaults))
                continue;
            Binding[] bindings = (Binding[])defaults.Clone();
            foreach (var (index, control) in controls)
                if ((uint)index < (uint)bindings.Length && TryParseBinding(control, out Binding binding))
                    bindings[index] = binding;
            _bindings[name] = bindings;
        }
    }

    public static string Serialize(Dictionary<string, string[]> actions) =>
        JsonSerializer.Serialize(actions, InputActionJsonContext.Default.DictionaryStringStringArray);

    public static bool IsValidControl(string control) => TryParseBinding(control, out _);

    public static string? ReadPressedControl()
    {
        foreach (KeyCode key in Input.DownKeys)
            if (key != KeyCode.Unknown && Input.IsKeyPressed(key))
                return key.ToString();
        foreach (MouseButton button in Input.DownMouseButtons)
            if (Input.IsMousePressed(button))
                return $"Mouse/{button}";
        return null;
    }

    private static Dictionary<string, string[]> ReadJson(string json) =>
        JsonSerializer.Deserialize(json, InputActionJsonContext.Default.DictionaryStringStringArray)
            ?? throw new JsonException("Invalid input actions.");

    private static Binding ParseBinding(string control) => TryParseBinding(control, out Binding binding)
        ? binding : throw new JsonException($"Unknown input control '{control}'.");

    private static bool TryParseBinding(string? control, out Binding binding)
    {
        binding = default;
        if (string.IsNullOrWhiteSpace(control))
            return false;
        control = control.Trim();
        if (control.StartsWith("Mouse/", StringComparison.OrdinalIgnoreCase))
        {
            string name = control[6..];
            if (Enum.TryParse(name, true, out MouseButton button) && Enum.IsDefined(button))
            {
                binding = new($"Mouse/{button}", Source.MouseButton, (int)button);
                return true;
            }
            Source source = name.ToUpperInvariant() switch
            {
                "X" => Source.MouseX,
                "Y" => Source.MouseY,
                "SCROLLX" => Source.ScrollX,
                "SCROLLY" => Source.ScrollY,
                _ => Source.Key,
            };
            if (source == Source.Key)
                return false;
            string axis = source.ToString();
            binding = new($"Mouse/{(source is Source.MouseX or Source.MouseY ? axis[5..] : axis)}", source);
            return true;
        }
        if (!Enum.TryParse(control, true, out KeyCode key) || key == KeyCode.Unknown || !Enum.IsDefined(key))
            return false;
        binding = new(key.ToString(), Source.Key, (int)key);
        return true;
    }
}
