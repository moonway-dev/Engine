namespace Engine.RHI;

public static class RhiBackendRegistry
{
    private static readonly List<IRhiFactory> Registered = [];

    public static IReadOnlyList<IRhiFactory> Factories => Registered;

    public static string AvailableNames => Registered.Count == 0
        ? "none"
        : string.Join(", ", Registered.Select(factory => factory.Name));

    public static void Register(IRhiFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        int existing = Registered.FindIndex(candidate => candidate.Backend == factory.Backend);
        if (existing >= 0)
            Registered[existing] = factory;
        else
            Registered.Add(factory);
    }

    public static void RegisterAll(params IRhiFactory[] factories)
    {
        ArgumentNullException.ThrowIfNull(factories);
        foreach (IRhiFactory factory in factories)
            Register(factory);
    }

    public static void Clear() => Registered.Clear();

    public static IRhiFactory? Find(GraphicsBackend backend)
    {
        foreach (IRhiFactory factory in Registered)
        {
            if (factory.Backend == backend)
                return factory;
        }
        return null;
    }

    public static IRhiFactory? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        if (TryParse(name, out GraphicsBackend backend) && Find(backend) is { } byBackend)
            return byBackend;
        string trimmed = name.Trim();
        foreach (IRhiFactory factory in Registered)
        {
            if (factory.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                return factory;
        }
        return null;
    }

    public static string NameOf(GraphicsBackend backend) => backend switch
    {
        GraphicsBackend.Null => "null",
        GraphicsBackend.Vulkan => "vulkan",
        GraphicsBackend.DirectX11 => "dx11",
        GraphicsBackend.DirectX12 => "dx12",
        GraphicsBackend.Metal => "metal",
        GraphicsBackend.OpenGL => "opengl",
        _ => backend.ToString().ToLowerInvariant(),
    };

    public static bool TryParse(string? name, out GraphicsBackend backend)
    {
        backend = GraphicsBackend.Null;
        if (string.IsNullOrWhiteSpace(name))
            return false;
        string value = name.Trim();
        switch (value.ToLowerInvariant())
        {
            case "null":
                backend = GraphicsBackend.Null;
                return true;
            case "vulkan":
            case "vk":
                backend = GraphicsBackend.Vulkan;
                return true;
            case "dx11":
            case "d3d11":
            case "directx11":
                backend = GraphicsBackend.DirectX11;
                return true;
            case "dx12":
            case "d3d12":
            case "directx12":
                backend = GraphicsBackend.DirectX12;
                return true;
            case "metal":
            case "mtl":
                backend = GraphicsBackend.Metal;
                return true;
            case "gl":
            case "opengl":
                backend = GraphicsBackend.OpenGL;
                return true;
        }
        return Enum.TryParse(value, ignoreCase: true, out backend) && Enum.IsDefined(backend);
    }
}
