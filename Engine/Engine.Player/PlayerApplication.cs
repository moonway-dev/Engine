using Application = Engine.Core.Application;
﻿using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Engine.Backends.Direct3D11;
using Engine.Backends.Direct3D12;
using Engine.Backends.Null;
using Engine.Backends.Vulkan;
using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Platform;
using Engine.RHI;
using Engine.Rendering;
using Engine.Scripting;
using Engine.Scene;

namespace Engine.Player;

public static class PlayerApplication
{
    public const string PackKeyMetadataName = "EnginePackKey";

    public static int Run(string[] args)
    {
        PlayerOptions options = PlayerOptions.Parse(args);
        string projectRoot = ResolveProjectRoot(options.ProjectPath);
        AssetPackSet? packs = MountPack(projectRoot);
        PlayerBuildInfo buildInfo = PlayerBuildInfo.Load(projectRoot);
        Engine.Scripting.Application.GameName = string.IsNullOrWhiteSpace(buildInfo.ProductName)
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(projectRoot)) : buildInfo.ProductName;
        PlayerTemporalPreferences graphicsPreferences = new(projectRoot, buildInfo.ProductName);
        if (options.ScenePath is null && buildInfo.StartupScene.Length > 0)
        {
            string startup = Path.Combine(projectRoot, buildInfo.StartupScene.Replace('/', Path.DirectorySeparatorChar));
            if (VirtualFileSystem.Exists(startup))
                options.WithScenePath(startup);
        }

        RhiModule rhiModule;
        RendererModule renderer;
        using (JsonDocument? document = PlayerSettingsApplier.Load(projectRoot))
        {
            JsonElement settings = document?.RootElement ?? default;
            TemporalSettings temporal = FrameBenchmark.Enabled ? default : graphicsPreferences.Load(PlayerSettingsApplier.ReadTemporal(settings));
            try
            {
                rhiModule = CreateRhiModule(options, PlayerSettingsApplier.ReadVSync(settings), buildInfo.DefaultRhi,
                    temporal);
            }
            catch (InvalidOperationException exception)
            {
                Console.Error.WriteLine(exception.Message);
                return 1;
            }
            renderer = new(rhiModule, Path.Combine(projectRoot, "Shaders"))
            {
                ShaderCacheDirectory = Path.Combine(projectRoot, "Cache", "Shaders"),
                ProjectRoot = projectRoot,
                CloudsCacheDirectory = Path.Combine(projectRoot, "Cache", "Clouds"),
            };
            PlayerSettingsApplier.Apply(renderer, settings);
            renderer.TemporalSettings = temporal;
        }
        PhysicsModule physics = new();
        ApplyPhysicsLayerConfig(projectRoot, physics);
        ScriptingModule scripting = ScriptingModule.ForProjectRoot(projectRoot);
        scripting.Physics = physics;
        scripting.Renderer = renderer;
        scripting.AssetsRoot = projectRoot;
        scripting.PrecompiledScripts = buildInfo.PrecompiledScripts;
        scripting.TemporalSettingsChanged = graphicsPreferences.Save;
        LoadScriptAssembly(packs, buildInfo, scripting, projectRoot);
        SceneBehavioursModule behaviours = new();
        Engine.Animation.AnimationModule animation = new();
        Engine.Audio.AudioModule audio = new(projectRoot);
        Engine.UI.UiModule ui = new(rhiModule, renderer, projectRoot);
        PlayerRuntimeModule player = new(options, rhiModule, renderer, physics, scripting, behaviours, audio, ui, projectRoot);

        ApplicationBuilder builder = ApplicationBuilder
            .Create()
            .AddLoggerSink(new FileLogSink(Path.Combine("Logs"), "player"));
        if (!OperatingSystem.IsWindows() || Console.IsOutputRedirected)
            builder.AddLoggerSink(new ConsoleLogSink(LogLevel.Information));
        builder
            .AddModule(new PlatformModule(new WindowDescription
            {
                Title = string.IsNullOrWhiteSpace(buildInfo.ProductName) ? "Engine Player" : buildInfo.ProductName,
                Width = options.Width > 0 ? options.Width : 1280,
                Height = options.Height > 0 ? options.Height : 720,
                Fullscreen = options.Width <= 0 && options.Height <= 0 ? FullscreenMode.Borderless : FullscreenMode.Windowed,
                MonitorIndex = -1,
            }))
            .AddModule(rhiModule)
            .AddModule(player.CreateAssetLifetime())
            .AddModule(scripting)
            .AddModule(physics)
            .AddModule(behaviours)
            .AddModule(animation)
            .AddModule(ui)
            .AddModule(new SplashScreenModule(ui, player, options))
            .AddModule(player)
            .AddModule(audio)
            .AddModule(renderer);
        Application application = builder.Build();
        if (FrameBenchmark.Enabled)
            player.BenchmarkApplication = application;
        int exitCode;
        try
        {
            application.Run();
            exitCode = application.Context.ExitCode;
        }
        finally
        {
            VirtualFileSystem.UnmountAll();
            packs?.Dispose();
        }
        return exitCode;
    }

    private static void ApplyPhysicsLayerConfig(string projectRoot, PhysicsModule physics)
    {
        string? json = VirtualFileSystem.TryReadAllText(ProjectFilePath.Resolve(projectRoot));
        if (json is null)
            return;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return;
            if (document.RootElement.TryGetProperty("PhysicsLayers", out JsonElement layersElement) && layersElement.ValueKind == JsonValueKind.Array)
            {
                List<string> names = [];
                foreach (JsonElement name in layersElement.EnumerateArray())
                    if (name.ValueKind == JsonValueKind.String)
                        names.Add(name.GetString() ?? string.Empty);
                Engine.Physics.PhysicsLayers.SetNames(names);
            }
            if (document.RootElement.TryGetProperty("LayerCollisionMasks", out JsonElement masksElement) && masksElement.ValueKind == JsonValueKind.Array)
            {
                List<long> masks = [];
                foreach (JsonElement mask in masksElement.EnumerateArray())
                    if (mask.ValueKind == JsonValueKind.Number && mask.TryGetInt64(out long value))
                        masks.Add(value);
                physics.SetLayerMasks(masks);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }

    private static AssetPackSet? MountPack(string projectRoot)
    {
        string manifestPath = Path.Combine(projectRoot, "manifest.bin");
        if (!File.Exists(manifestPath))
            return null;
        byte[]? key = ReadEmbeddedPackKey();
        AssetPackSet packs = AssetPackSet.Load(manifestPath, key);
        VirtualFileSystem.Mount(projectRoot, packs);
        return packs;
    }

    private static byte[]? ReadEmbeddedPackKey()
    {
        Assembly assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        foreach (AssemblyMetadataAttribute metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (metadata.Key.Equals(PackKeyMetadataName, StringComparison.Ordinal))
            {
                try
                {
                    return PackCrypto.ParseKeyHex(metadata.Value ?? string.Empty);
                }
                catch (Exception exception) when (exception is InvalidDataException or FormatException or ArgumentException)
                {
                    throw new InvalidDataException("The embedded pack key is invalid; the build is corrupted.");
                }
            }
        }
        return null;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The LoadFromStream call is after a RuntimeFeature.IsDynamicCodeSupported guard; Native AOT never opens or loads the scripts DLL.")]
    private static void LoadScriptAssembly(AssetPackSet? packs, PlayerBuildInfo buildInfo, ScriptingModule scripting, string projectRoot)
    {
        if (packs is null)
            return;
        scripting.PrecompiledScripts = true;
        const string key = "Scripts/Scripts.dll";
        if (!packs.Exists(key))
            return;
        if (buildInfo.PrecompiledScripts || !RuntimeFeature.IsDynamicCodeSupported)
            return;
        using Stream stream = packs.OpenRead(key);
        using MemoryStream memory = new();
        stream.CopyTo(memory);
        string[] plugins = Engine.Assets.DllPluginSettings.Find(projectRoot, System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier);
        memory.Position = 0;
        new ScriptLoadContext(plugins).LoadFromStream(memory);
    }

    internal static string ResolveProjectRoot(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string full = Path.GetFullPath(explicitPath);
            if (File.Exists(full) && full.EndsWith(".project", StringComparison.OrdinalIgnoreCase))
                return Path.GetDirectoryName(full) ?? throw new DirectoryNotFoundException($"Project directory for '{full}' not found.");
            if (Directory.Exists(full))
                return full;
            throw new DirectoryNotFoundException($"Project directory '{full}' not found.");
        }
        string packaged = Path.Combine(AppContext.BaseDirectory, "Data");
        if (!File.Exists(Path.Combine(packaged, "manifest.bin")) && !File.Exists(ProjectFilePath.Resolve(packaged)))
            packaged = Path.Combine(AppContext.BaseDirectory, "data");
        if (File.Exists(Path.Combine(packaged, "manifest.bin")) || File.Exists(ProjectFilePath.Resolve(packaged)))
            return packaged;
        string? current = Directory.GetCurrentDirectory();
        for (int i = 0; i < 6 && current is not null; i++)
        {
            string candidate = Path.Combine(current, "Projects", "Showcase");
            if (Directory.Exists(candidate) && File.Exists(ProjectFilePath.Resolve(candidate)))
                return candidate;
            current = Path.GetDirectoryName(current);
        }
        throw new DirectoryNotFoundException(
            "No packaged build at '<exe>/Data' and no local Projects/Showcase found. Pass --project <path>.");
    }

    private static RhiModule CreateRhiModule(PlayerOptions options, bool vsync, string defaultBackend, TemporalSettings temporal)
    {
        RhiBackendRegistry.RegisterAll(new VulkanRHIFactory(), new D3D12RHIFactory(), new D3D11RHIFactory(), new NullRHIFactory());
        bool fromArgument = !string.IsNullOrWhiteSpace(options.RequestedBackendName);
        string requested = fromArgument ? options.RequestedBackendName! : defaultBackend;
        if (requested.Length > 0)
            Console.Error.WriteLine($"[rhi] requesting backend '{requested}' ({(fromArgument ? "--backend" : "build default")})");
        return RhiBootstrap.Create(new RhiRequest
        {
            ApplicationName = "EnginePlayer",
            Validation = options.Validation,
            VSync = options.VSync && vsync,
            Temporal = temporal,
        }, requested.Length > 0 ? requested : null);
    }
}

public sealed class PlayerBuildInfo
{
    public string ProductName { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Mode { get; init; } = string.Empty;
    public string StartupScene { get; init; } = string.Empty;
    // Backend the build was made for; an explicit --backend argument still overrides it.
    public string DefaultRhi { get; init; } = string.Empty;
    public IReadOnlyList<string> ShaderTargets { get; init; } = [];

    public bool PrecompiledScripts => Mode.Equals("Aot", StringComparison.OrdinalIgnoreCase);

    public static PlayerBuildInfo Load(string projectRoot)
    {
        string buildInfoPath = Path.Combine(projectRoot, "build.json");
        string? json = VirtualFileSystem.TryReadAllText(buildInfoPath);
        if (json is not null)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                return new PlayerBuildInfo
                {
                    ProductName = ReadString(root, "productName", string.Empty),
                    Version = ReadString(root, "version", string.Empty),
                    Mode = ReadString(root, "mode", string.Empty),
                    StartupScene = ReadString(root, "startupScene", string.Empty),
                    DefaultRhi = ReadString(root, "defaultRhi", string.Empty),
                    ShaderTargets = ReadStringArray(root, "shaderTargets"),
                };
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
            }
        }
        string? projectJson = VirtualFileSystem.TryReadAllText(ProjectFilePath.Resolve(projectRoot));
        if (projectJson is null)
            return new PlayerBuildInfo();
        try
        {
            using JsonDocument document = JsonDocument.Parse(projectJson);
            JsonElement root = document.RootElement;
            JsonElement build = root.TryGetProperty("Build", out JsonElement buildElement) && buildElement.ValueKind == JsonValueKind.Object
                ? buildElement
                : default;
            return new PlayerBuildInfo
            {
                ProductName = build.ValueKind == JsonValueKind.Object ? ReadString(build, "ProductName", string.Empty) : string.Empty,
                Version = build.ValueKind == JsonValueKind.Object ? ReadString(build, "Version", string.Empty) : string.Empty,
                Mode = build.ValueKind == JsonValueKind.Object ? ReadString(build, "Mode", string.Empty) : string.Empty,
                StartupScene = ReadString(root, "LastScene", string.Empty),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new PlayerBuildInfo();
        }
    }

    private static string ReadString(JsonElement element, string name, string fallback)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
            return fallback;
        return value.GetString() ?? fallback;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
            return [];
        List<string> values = [];
        foreach (JsonElement entry in value.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } text)
                values.Add(text);
        }
        return values;
    }
}
