using Engine.Assets;
using Engine.Core;
using Engine.Editor;
using Engine.Editor.Build;
using Engine.Editor.Documents;
using Engine.RHI;
using Engine.Scripting;
using Engine.Shaders;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class BuildPipelineTests : IDisposable
{
    private readonly string _root;

    public BuildPipelineTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "engine-build-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "Scenes"));
        Directory.CreateDirectory(Path.Combine(_root, "Materials"));
        Directory.CreateDirectory(Path.Combine(_root, "Textures"));
        Directory.CreateDirectory(Path.Combine(_root, "Models"));
        Directory.CreateDirectory(Path.Combine(_root, "Scripts"));
        Directory.CreateDirectory(Path.Combine(_root, "Animation"));

        const string textureGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01";
        const string modelGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa02";
        WriteFile("Textures/albedo.png", [1, 2, 3, 4]);
        WriteFile("Textures/albedo.png.meta", Meta(textureGuid));
        WriteFile("Models/mesh.obj", "v 0 0 0\nv 1 0 0\nv 1 1 0\nf 1 2 3\n");
        WriteFile("Models/mesh.obj.meta", Meta(modelGuid));
        WriteFile("Materials/Sample.mat",
            $$"""{ "AlbedoTexture": "guid:{{textureGuid}}", "Model": "guid:{{modelGuid}}" }""");
        WriteFile("Materials/Sample.mat.meta", Meta("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa03"));
        WriteFile("Scenes/Main.scene",
            $$"""{ "objects": [ { "name": "Cube", "components": [ { "type": "MeshRenderer", "properties": { "ResourceKey": "Models/mesh.obj", "MaterialAsset": "guid:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa03" } }, { "type": "AnimationPlayer", "properties": { "Model": "Models/mesh.obj", "LibraryAsset": "Animation/Hero.animlib" } } ] } ] }""");
        WriteFile("Scenes/Main.scene.meta", Meta("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa04"));
        WriteFile("Animation/Idle.anim", """{ "name": "Idle" }""");
        WriteFile("Animation/Idle.anim.meta", Meta("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa06"));
        WriteFile("Animation/Hero.animlib", """{ "name": "Hero", "clips": [ { "name": "Idle", "clip": "Animation/Idle.anim" } ] }""");
        WriteFile("Animation/Hero.animlib.meta", Meta("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa07"));
        WriteFile("Scripts/TestScript.cs",
            """
            public sealed class TestScript : Engine.Scripting.ScriptBehaviour
            {
                public float Speed;
            }
            """);
        WriteFile("Scripts/TestScript.cs.meta", Meta("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa05"));
        WriteFile("TestGame.project", """{ "LastScene": "Scenes/Main.scene", "Exposure": 1.5 }""");
        Directory.CreateDirectory(Path.Combine(_root, "Shaders"));
        WriteFile("Shaders/PBR.slang", "void vsMain() {}\n");
    }

    [Fact]
    public void FailedBuildDoesNotReportCompletedProgress()
    {
        List<(int Steps, string Stage)> progress = [];
        BuildRunner runner = new(new BuildRequest
        {
            ProjectRoot = _root,
            EngineRoot = _root,
            Profile = new EngineBuildProfile(),
            Progress = (steps, stage) => progress.Add((steps, stage)),
        });

        Assert.False(runner.Run().Success);
        Assert.Equal((0, "Validating"), Assert.Single(progress));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ApplicationIconContainsResizedImagesWithCorrectPixelsAndAlpha()
    {
        ImageData image = new(
            [255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 64, 255, 255, 255, 0], 2, 2, 4);
        string path = Path.Combine(_root, "application.ico");
        BuildRunner.WriteApplicationIcon(image, path);

        using BinaryReader reader = new(File.OpenRead(path));
        Assert.Equal(0, reader.ReadUInt16());
        Assert.Equal(1, reader.ReadUInt16());
        Assert.Equal(4, reader.ReadUInt16());
        int[] sizes = [256, 48, 32, 16];
        List<(int Size, int Length, int Offset)> entries = [];
        foreach (int size in sizes)
        {
            Assert.Equal(size == 256 ? 0 : size, reader.ReadByte());
            Assert.Equal(size == 256 ? 0 : size, reader.ReadByte());
            Assert.Equal(0, reader.ReadByte());
            Assert.Equal(0, reader.ReadByte());
            Assert.Equal(1, reader.ReadUInt16());
            Assert.Equal(32, reader.ReadUInt16());
            int length = reader.ReadInt32();
            int offset = reader.ReadInt32();
            Assert.Equal(40 + size * size * 4 + ((size + 31) / 32) * 4 * size, length);
            entries.Add((size, length, offset));
        }
        int expectedOffset = 6 + sizes.Length * 16;
        foreach ((int size, int length, int offset) in entries)
        {
            Assert.Equal(expectedOffset, offset);
            expectedOffset += length;
            reader.BaseStream.Position = offset;
            Assert.Equal(40, reader.ReadInt32());
            Assert.Equal(size, reader.ReadInt32());
            Assert.Equal(size * 2, reader.ReadInt32());
            Assert.Equal(1, reader.ReadUInt16());
            Assert.Equal(32, reader.ReadUInt16());
            reader.BaseStream.Position = offset + 40;
            Assert.Equal(new byte[] { 255, 0, 0, 64 }, reader.ReadBytes(4));
            reader.BaseStream.Position = offset + 40 + (size - 1) * 4;
            Assert.Equal(new byte[] { 255, 255, 255, 0 }, reader.ReadBytes(4));
            reader.BaseStream.Position = offset + 40 + (size - 1) * size * 4;
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, reader.ReadBytes(4));
            reader.BaseStream.Position = offset + 40 + (size * size - 1) * 4;
            Assert.Equal(new byte[] { 0, 255, 0, 128 }, reader.ReadBytes(4));
        }
        Assert.Equal(expectedOffset, reader.BaseStream.Length);
    }

    [Fact]
    public void GenerateConfigurationJsonContext_RegistersSectionMetadataAtModuleInitialization()
    {
        string generated = AssetBundler.GenerateConfigurationJsonContext(["global::Game.DisplaySection"]);

        Assert.Contains("[JsonSerializable(typeof(global::Game.DisplaySection), TypeInfoPropertyName = \"RegisteredType0\")]", generated);
        Assert.Contains("UseStringEnumConverter = true", generated);
        Assert.Contains("internal static void Register()", generated);
        Assert.Contains("global::Engine.Core.EngineConfiguration.RegisterSectionType(Default.RegisteredType0);", generated);
    }

    [Fact]
    public void Collect_BundlesScenesAndReferencedAssets()
    {
        AssetBundler.BundleResult result = AssetBundler.Collect(NewRequest(), Path.Combine(_root, "Shaders"), includeScriptAssembly: false);

        Assert.True(result.Entries.ContainsKey("Scenes/Main.scene"));
        Assert.True(result.Entries.ContainsKey("Scenes/Main.scene.meta"));
        Assert.True(result.Entries.ContainsKey("Materials/Sample.mat"));
        Assert.True(result.Entries.ContainsKey("Textures/albedo.png"));
        Assert.True(result.Entries.ContainsKey("Textures/albedo.png.meta"));
        Assert.True(result.Entries.ContainsKey("Models/mesh.obj"));
        Assert.True(result.Entries.ContainsKey("TestGame.project"));
        Assert.True(result.Entries.ContainsKey("build.json"));
        Assert.True(result.Entries.ContainsKey("Shaders/PBR.slang"));
        Assert.False(result.Entries.ContainsKey("Scripts/Scripts.dll"));
        Assert.Contains("Scenes/Main.scene", result.Scenes);
        Assert.True(result.Entries.ContainsKey("Animation/Hero.animlib"));
        Assert.True(result.Entries.ContainsKey("Animation/Idle.anim"));
        Assert.Equal(5, result.ReferencedAssets.Count);
    }

    [Fact]
    public void PlayerOutput_KeepsUiAssetsOnlyInDataPacks()
    {
        WriteFile("Interface/Nested/Hud.xaml", "<Grid />");
        WriteFile("Controls.actions", """{"Jump":["Space"]}""");
        WriteFile("Interface/Nested/Fonts/Custom.ttf", [1, 2, 3]);
        WriteFile("Engine/Engine.UI/Fonts/Default.ttf", [4, 5, 6]);
        WriteFile("Engine/Engine.UI/Shaders/UiComposite.slang", "void psMain() {}\n");
        WriteFile("Engine/Engine.Editor/Icons/logo.png", [7, 8, 9]);
        WriteFile("Shaders/Splash.slang", "void psMain() {}\n");
        WriteFile(".publish/Branding/logo.png", [7, 8, 9]);
        WriteFile(".publish/TestGame.exe", [10]);
        WriteFile(".publish/runtimes/win-x64/native/libSkiaSharp.dll", [11]);
        WriteFile(".publish/runtimes/linux-x64/native/libsample.so.1", [12]);
        WriteFile(".publish/content/Fonts/Default.TTF", [13]);
        WriteFile(".publish/content/Shaders/UiComposite.slang", [14]);
        WriteFile(".publish/content/Hud.xaml", "<Grid />");

        AssetBundler.BundleResult bundle = AssetBundler.Collect(NewRequest(), Path.Combine(_root, "Shaders"),
            includeScriptAssembly: false, additionalShaderDirectories: [Path.Combine(_root, "Engine", "Engine.UI", "Shaders")]);
        string output = Path.Combine(_root, "Builds", "TestGame");
        AssetPackWriter.PackResult packed = AssetPackWriter.Write(Path.Combine(output, "Data"), bundle.Entries, null);
        string executable = BuildRunner.Organize(Path.Combine(_root, ".publish"), output, "TestGame");

        using AssetPackSet set = AssetPackSet.Load(packed.ManifestPath);
        Assert.Equal([1, 2, 3], ReadAll(set.OpenRead("Interface/Nested/Fonts/Custom.ttf")));
        Assert.False(set.Exists("Fonts/Default.ttf"));
        Assert.True(set.Exists("Interface/Nested/Hud.xaml"));
        Assert.True(set.Exists("Controls.actions"));
        Assert.True(set.Exists("Shaders/UiComposite.slang"));
        Assert.True(set.Exists("Shaders/Splash.slang"));
        Assert.Equal([7, 8, 9], ReadAll(set.OpenRead("Branding/logo.png")));
        Assert.False(Directory.Exists(Path.Combine(output, "Branding")));
        Assert.DoesNotContain(set.ListFiles(), path => path.StartsWith(".publish/", StringComparison.Ordinal));
        Assert.True(File.Exists(executable));
        Assert.True(File.Exists(Path.Combine(output, "runtimes", "win-x64", "native", "libSkiaSharp.dll")));
        Assert.True(File.Exists(Path.Combine(output, "runtimes", "linux-x64", "native", "libsample.so.1")));
        Assert.False(Directory.Exists(Path.Combine(output, "content")));
        Assert.All(Directory.GetFiles(Path.Combine(output, "Data")), path =>
            Assert.True(Path.GetFileName(path) == "manifest.bin" || Path.GetExtension(path) == ".pack"));
    }

    [Fact]
    public void PlayerOutput_RetainsStagedTemporalRuntimeTree()
    {
        WriteFile(".publish/TestGame.exe", [1]);
        WriteFile(".publish/Data/ThirdParty/Engine.Temporal.Native.dll", [2]);
        WriteFile(".publish/Data/ThirdParty/streamline/sl.interposer.dll", [3]);
        WriteFile(".publish/Data/ThirdParty/streamline/configs/sl.json", "{}");
        WriteFile(".publish/Data/ThirdParty/fidelityfx/LICENSE.txt", "License");
        WriteFile(".publish/content/Data/ThirdParty/unrelated.json", "{}");
        WriteFile(".publish/Data/ThirdParty-extras/unrelated.json", "{}");
        string output = Path.Combine(_root, "Builds", "TestGame");

        string executable = BuildRunner.Organize(Path.Combine(_root, ".publish"), output, "TestGame");

        Assert.Equal(Path.Combine(output, "TestGame.exe"), executable);
        Assert.True(File.Exists(Path.Combine(output, "Data", "ThirdParty", "Engine.Temporal.Native.dll")));
        Assert.True(File.Exists(Path.Combine(output, "Data", "ThirdParty", "streamline", "sl.interposer.dll")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(output, "Data", "ThirdParty", "streamline", "configs", "sl.json")));
        Assert.Equal("License", File.ReadAllText(Path.Combine(output, "Data", "ThirdParty", "fidelityfx", "LICENSE.txt")));
        Assert.False(Directory.Exists(Path.Combine(output, "content")));
        Assert.False(Directory.Exists(Path.Combine(output, "Data", "ThirdParty-extras")));
    }

    [Theory]
    [InlineData(ShaderBytecodeKind.SpirV)]
    [InlineData(ShaderBytecodeKind.Dxil)]
    [InlineData(ShaderBytecodeKind.Dxbc)]
    public void ShaderWarmup_RequestsTemporalAndRayReconstructionCacheVariants(ShaderBytecodeKind target)
    {
        var requests = new List<(string Source, (ShaderStage Stage, string EntryPoint)[] Entries, IReadOnlyDictionary<string, string?>? Defines)>();
        string shaders = Path.Combine(_root, "Shaders");
        ShaderWarmup.CompileAll(target, shaders, shaders,
            (source, entries, defines) => requests.Add((Path.GetFileName(source), entries, defines)));

        var clusteredLighting = Assert.Single(requests, request => request.Source == "ClusteredLightCull.slang");
        Assert.Equal((ShaderStage.Compute, "csMain"), Assert.Single(clusteredLighting.Entries));
        foreach (string source in new[] { "SSR.slang", "SSAO.slang", "AoTemporal.slang", "AoSpatial.slang", "AoComposite.slang" })
            Assert.Contains(requests, request => request.Source == source
                && request.Entries.SequenceEqual([(ShaderStage.Compute, "csMain")])
                && request.Defines is null);
        foreach (string source in new[] { "Decal.slang", "DecalTrail.slang" })
        foreach (string variant in new[] { "0", "1" })
            Assert.Contains(requests, request => request.Source == source
                && request.Entries.SequenceEqual([(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")])
                && request.Defines is { Count: 1 } defines && defines.GetValueOrDefault("DECAL_RT") == variant);
        var temporal = requests.Where(request => request.Source == "TemporalInputs.slang").ToArray();
        foreach (bool temporalMrt in new[] { false, true })
        foreach (bool specularMrt in new[] { false, true })
        foreach (bool instanced in new[] { false, true })
            Assert.Contains(requests, request => request.Source == "PBR.slang"
                && request.Entries.SequenceEqual([(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")])
                && request.Defines is { } pbr && pbr.GetValueOrDefault("SSR_MRT") == "1"
                && pbr.ContainsKey("TEMPORAL_MRT") == temporalMrt
                && pbr.ContainsKey("SPECULAR_MRT") == specularMrt
                && pbr.ContainsKey("MESH_INSTANCING") == instanced
                && pbr.Count == 1 + (temporalMrt ? 1 : 0) + (specularMrt ? 1 : 0) + (instanced ? 1 : 0));
        if (target == ShaderBytecodeKind.Dxbc)
        {
            Assert.Empty(temporal);
            return;
        }

        Assert.Equal(new[] { "motionMain", "rayGuidesMain", "reactiveMaskMain", "fallbackMain" }.Order(), temporal.Select(request =>
        {
            Assert.Null(request.Defines);
            var entry = Assert.Single(request.Entries);
            Assert.Equal(ShaderStage.Compute, entry.Stage);
            return entry.EntryPoint;
        }).Order());

        Assert.Contains(requests, request => request.Source == "PBR.slang"
            && request.Entries.SequenceEqual([(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")])
            && request.Defines is { Count: 3 } defines
            && defines.GetValueOrDefault("TEMPORAL_MRT") == "1" && defines.GetValueOrDefault("SPECULAR_MRT") == "1"
            && defines.GetValueOrDefault("SSR_MRT") == "1");
        foreach (string source in new[] { "RtReflections.slang", "RtGi.slang", "RTAO.slang" })
        foreach (string capacity in new[] { "120", "1536" })
            Assert.Contains(requests, request => request.Source == source
                && request.Entries.SequenceEqual([(ShaderStage.RayGeneration, "rayGen"), (ShaderStage.Miss, "missMain"), (ShaderStage.ClosestHit, "closestHitMain")])
                && request.Defines is { Count: 1 } defines && defines.GetValueOrDefault("RT_MATERIAL_TEXTURE_COUNT") == capacity);
    }

    [Fact]
    public void ShaderWarmup_CompilesNestedArbitraryShaderWithNestedIncludeAndExcludesServiceDirectories()
    {
        WriteFile("Arbitrary/Deep/Effect.slang", """
            //#postprocess
            #include "NestedInclude.slang"
            struct FullscreenVertexOutput
            {
                float4 position : SV_Position;
                float2 uv : TEXCOORD;
            };
            [shader("vertex")]
            FullscreenVertexOutput vsMain(uint vertexId : SV_VertexID)
            {
                FullscreenVertexOutput output;
                float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
                output.position = float4(uv * 2.0 - 1.0, 0.0, 1.0);
                output.uv = uv;
                return output;
            }
            [shader("fragment")]
            float4 psMain(FullscreenVertexOutput input) : SV_Target
            {
                return nestedColor(input.uv);
            }
            """);
        WriteFile("Arbitrary/Shared/NestedInclude.slang", "float4 nestedColor(float2 uv) { return float4(uv, 0.0, 1.0); }");
        WriteFile("Cache/Ignored.slang", "//#postprocess\nthis is not valid slang");
        WriteFile("Builds/Ignored.slang", "//#postprocess\nthis is not valid slang");
        string engineShaders = Path.Combine(_root, "Shaders");
        SlangShaderCompiler compiler = new(cacheDirectory: Path.Combine(_root, "Cache", "Warmup"));

        ShaderWarmup.WarmupResult result = ShaderWarmup.CompileProjectShaders(compiler, _root, engineShaders);

        Assert.Equal(1, result.Compiled);
        Assert.Equal(0, result.Failed);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void InputActionsDocumentSavesEditsWithUndoAndRedo()
    {
        WriteFile("Controls.actions", """{"Jump":["Space"]}""");
        string path = Path.Combine(_root, "Controls.actions");
        InputActionsDocument document = new(path);
        document.Edit(actions => actions["Jump"] = ["Mouse/Right", "J"]);
        Assert.True(document.IsDirty);
        Assert.True(document.History.Undo());
        Assert.Equal("Space", Assert.Single(document.Actions["Jump"]));
        Assert.True(document.History.Redo());
        document.Save();
        Assert.False(document.IsDirty);
        Assert.Equal(new[] { "Mouse/Right", "J" }, InputActionAsset.Load(path).GetBindings("Jump"));
    }

    [Fact]
    public void Collect_BundlesAudioAssetsAndReferences()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Audio"));
        WriteFile("Audio/tone.wav", [1, 2, 3, 4]);
        WriteFile("Scenes/Main.scene",
            """{ "objects": [ { "name": "Speaker", "components": [ { "type": "AudioSource", "properties": { "Clip": "Audio/tone.wav" } } ] } ] }""");

        AssetBundler.BundleResult result = AssetBundler.Collect(NewRequest(), Path.Combine(_root, "Shaders"), includeScriptAssembly: false);

        Assert.True(result.Entries.ContainsKey("Audio/tone.wav"));
        Assert.Contains("Audio/tone.wav", result.ReferencedAssets);
    }

    [Fact]
    public void Collect_TracksTerrainFoliageAndMaterialDependencies()
    {
        Engine.Rendering.TerrainData terrain = new(33, 33);
        terrain.SetFoliagePrototype(new(Guid.NewGuid(), Engine.Rendering.TerrainFoliageKind.StaticMesh,
            Mesh: "guid:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa02", Material: "Materials/Sample.mat"));
        terrain.SetFoliagePrototype(new(Guid.NewGuid(), Engine.Rendering.TerrainFoliageKind.Texture,
            Texture: "Textures/grass.png"));
        terrain.SetFoliagePrototype(new(Guid.NewGuid(), Engine.Rendering.TerrainFoliageKind.Texture));
        using var data = new MemoryStream();
        terrain.Save(data);
        WriteFile("Models/Field.terrain", data.ToArray());
        WriteFile("Textures/grass.png", [8, 9]);
        WriteFile("Scenes/Main.scene", """{"TerrainData":"Models/Field.terrain"}""");

        var result = AssetBundler.Collect(NewRequest(), Path.Combine(_root, "Shaders"), includeScriptAssembly: false);
        foreach (string key in new[] { "Models/Field.terrain", "Models/mesh.obj", "Materials/Sample.mat", "Textures/albedo.png", "Textures/grass.png" })
        {
            Assert.Contains(key, result.ReferencedAssets);
            Assert.Contains(key, result.Entries.Keys);
        }
    }

    [Fact]
    public void Collect_ExcludesProjectCSharpSourcesButKeepsArbitraryAssets()
    {
        WriteFile("ProjectSource.cs", "public sealed class ProjectSource {}\n");
        WriteFile("Generated.g.cs", "public sealed class Generated {}\n");
        WriteFile("Data/readme.txt", "runtime asset\n");

        AssetBundler.BundleResult result = AssetBundler.Collect(NewRequest(), Path.Combine(_root, "Shaders"), includeScriptAssembly: false);

        Assert.DoesNotContain("ProjectSource.cs", result.Entries.Keys);
        Assert.DoesNotContain("Generated.g.cs", result.Entries.Keys);
        Assert.DoesNotContain("Scripts/TestScript.cs", result.Entries.Keys);
        Assert.Contains("Data/readme.txt", result.Entries.Keys);
    }

    [Fact]
    public void Collect_CompilesScriptAssemblyForManagedBuilds()
    {
        AssetBundler.BundleResult result = AssetBundler.Collect(NewRequest(), Path.Combine(_root, "Shaders"), includeScriptAssembly: true);
        byte[] assembly = result.Entries["Scripts/Scripts.dll"];
        Assert.True(assembly.Length > 0);
        Assert.Equal(1, result.ScriptCount);
    }

    [Fact]
    public void Collect_RewritesStartupSceneInProjectFile()
    {
        WriteFile("TestGame.project", """
            {
              "LastScene": "Scenes/Old.scene",
              "AudioMixers": [{ "Id": "c1ce78ce-cab5-4600-92c7-8fd228810f64", "Name": "Music", "Volume": 0.4 }]
            }
            """);
        AssetBundler.BundleResult result = AssetBundler.Collect(NewRequest(startupScene: "Scenes/Main.scene"), Path.Combine(_root, "Shaders"), includeScriptAssembly: false);
        string project = System.Text.Encoding.UTF8.GetString(result.Entries["TestGame.project"]);
        Assert.Contains("\"LastScene\": \"Scenes/Main.scene\"", project);
        using var settings = System.Text.Json.JsonDocument.Parse(project);
        var mixer = Assert.Single(settings.RootElement.GetProperty("AudioMixers").EnumerateArray());
        Assert.Equal("Music", mixer.GetProperty("Name").GetString());
        Assert.Equal(0.4f, mixer.GetProperty("Volume").GetSingle());
        string buildInfo = System.Text.Encoding.UTF8.GetString(result.Entries["build.json"]);
        Assert.Contains("startupScene", buildInfo);
    }

    [Fact]
    public void PackWriter_Set_RoundTripsUnencrypted()
    {
        Dictionary<string, byte[]> entries = new(StringComparer.Ordinal)
        {
            ["Scenes/Main.scene"] = [1, 2, 3],
            ["Materials/Sample.mat"] = [4, 5],
        };
        AssetPackWriter.PackResult packed = AssetPackWriter.Write(Path.Combine(_root, "data"), entries, encryptionKey: null);
        Assert.Equal(2, packed.EntryCount);
        Assert.Equal(1, packed.ChunkCount);

        AssetPackSet set = AssetPackSet.Load(packed.ManifestPath);
        Assert.Equal([1, 2, 3], ReadAll(set.OpenRead("Scenes/Main.scene")));
        Assert.Equal([4, 5], ReadAll(set.OpenRead("Materials/Sample.mat")));
        Assert.Contains("Scenes/Main.scene", set.ListFiles());
        set.Dispose();
    }

    [Fact]
    public void PackWriter_Set_RoundTripsEncrypted()
    {
        byte[] key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(PackCrypto.KeySizeBytes);
        Dictionary<string, byte[]> entries = new(StringComparer.Ordinal)
        {
            ["Textures/t.png"] = new byte[] { 9, 8, 7, 6, 5 },
            ["Textures/u.png"] = new byte[] { 1, 2, 3 },
        };
        AssetPackWriter.PackResult packed = AssetPackWriter.Write(Path.Combine(_root, "data"), entries, key);
        AssetPackSet set = AssetPackSet.Load(packed.ManifestPath, key);
        Assert.Equal(1, packed.ChunkCount);
        Assert.True(set.Encrypted);
        Assert.Equal([9, 8, 7, 6, 5], ReadAll(set.OpenRead("Textures/t.png")));
        Assert.Equal([1, 2, 3], ReadAll(set.OpenRead("Textures/u.png")));
        set.Dispose();

        Assert.Throws<InvalidDataException>(() => AssetPackSet.Load(packed.ManifestPath));
        byte[] wrongKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(PackCrypto.KeySizeBytes);
        AssetPackSet wrong = AssetPackSet.Load(packed.ManifestPath, wrongKey);
        Assert.Throws<System.Security.Cryptography.AuthenticationTagMismatchException>(() => ReadAll(wrong.OpenRead("Textures/t.png")));
        wrong.Dispose();
    }

    [Fact]
    public void PackWriter_SplitsLargeBatches()
    {
        Dictionary<string, byte[]> entries = new(StringComparer.Ordinal)
        {
            ["large.bin"] = new byte[16 * 1024 * 1024],
            ["small.bin"] = [1, 2, 3],
        };
        AssetPackWriter.PackResult packed = AssetPackWriter.Write(Path.Combine(_root, "data"), entries, null);
        Assert.Equal(2, packed.ChunkCount);
        using AssetPackSet set = AssetPackSet.Load(packed.ManifestPath);
        Assert.Equal(entries["large.bin"], ReadAll(set.OpenRead("large.bin")));
        Assert.Equal(entries["small.bin"], ReadAll(set.OpenRead("small.bin")));
    }
    [Fact]
    public void PackWriter_ChunkNameIsStablePerAsset()
    {
        byte[] payload = [1, 2, 3];
        string first = AssetPackWriter.ChunkName("Scenes/Main.scene", payload);
        Assert.Equal(AssetPackWriter.ChunkName(@"Scenes\Main.scene", payload), first);
        Assert.Equal(AssetPackWriter.ChunkName("Scenes/Main.scene", [1, 2, 3]), first);
        Assert.DoesNotContain("/", first);
        Assert.DoesNotContain("\\", first);
        Assert.EndsWith(".pack", first);
        Assert.NotEqual(AssetPackWriter.ChunkName("Scenes/Other.scene", payload), first);
        Assert.NotEqual(AssetPackWriter.ChunkName("Scenes/Main.scene", [9, 9, 9]), first);
    }

    [Fact]
    public void ProjectFilePath_ResolvesNamedFileInsidePack()
    {
        Dictionary<string, byte[]> entries = new(StringComparer.Ordinal)
        {
            ["TestGame.project"] = [1],
            ["Nested/Another.project"] = [2],
        };
        AssetPackWriter.PackResult packed = AssetPackWriter.Write(Path.Combine(_root, "data"), entries, null);
        string playerRoot = Path.Combine(_root, "player", "Data");
        using AssetPackSet pack = AssetPackSet.Load(packed.ManifestPath);
        try
        {
            VirtualFileSystem.Mount(playerRoot, pack);
            string projectPath = ProjectFilePath.Resolve(playerRoot);
            Assert.Equal(Path.Combine(playerRoot, "TestGame.project"), projectPath);
            Assert.True(VirtualFileSystem.Exists(projectPath));
        }
        finally
        {
            VirtualFileSystem.UnmountAll();
        }
    }

    [Fact]
    public void ProjectFilePath_SavesNewProjectByFolderNameAndResolvesLegacyFile()
    {
        string projectRoot = Path.Combine(_root, "TestGame");
        string scene = Path.Combine(projectRoot, "Scenes", "Main.scene");
        ProjectSettings.WriteLastScene(projectRoot, scene);
        Assert.True(File.Exists(Path.Combine(projectRoot, "TestGame.project")));

        string legacyRoot = Path.Combine(_root, "Legacy");
        string legacyPath = Path.Combine(legacyRoot, "Project.project");
        new ProjectSettings().Save(legacyPath);
        Assert.Equal(legacyPath, ProjectFilePath.Resolve(legacyRoot));
    }

    [Fact]
    public void VirtualFileSystem_FallsBackToDiskWhenUnmounted()
    {
        string file = Path.Combine(_root, "TestGame.project");
        Assert.True(VirtualFileSystem.Exists(file));
        Assert.Equal(File.ReadAllText(file), VirtualFileSystem.ReadAllText(file));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VirtualFileSystem_PackStampDoesNotReadPayload(bool encrypted)
    {
        byte[] payload = [1, 2, 3, 4, 5];
        byte[]? key = encrypted ? System.Security.Cryptography.RandomNumberGenerator.GetBytes(PackCrypto.KeySizeBytes) : null;
        Dictionary<string, byte[]> entries = new(StringComparer.Ordinal) { ["Textures/t.png"] = payload };
        AssetPackWriter.PackResult packed = AssetPackWriter.Write(Path.Combine(_root, "data"), entries, key);
        using AssetPackSet pack = AssetPackSet.Load(packed.ManifestPath, key);
        string chunkPath = Assert.Single(pack.Chunks).Path;
        using FileStream locked = new(chunkPath, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            VirtualFileSystem.Mount(_root, pack);
            Assert.Equal(((long)payload.Length, 0L), VirtualFileSystem.TryGetStamp(Path.Combine(_root, "Textures", "t.png")));
            Assert.Null(VirtualFileSystem.TryGetStamp(Path.Combine(_root, "Textures", "missing.png")));
        }
        finally
        {
            VirtualFileSystem.UnmountAll();
        }
    }

    [Fact]
    public void VirtualFileSystem_PackMounted_HidesUnlistedFiles()
    {
        Dictionary<string, byte[]> entries = new(StringComparer.Ordinal) { ["Only/This.asset"] = [1] };
        AssetPackWriter.PackResult packed = AssetPackWriter.Write(Path.Combine(_root, "data"), entries, null);
        try
        {
            using AssetPackSet pack = AssetPackSet.Load(packed.ManifestPath);
            VirtualFileSystem.Mount(_root, pack);
            Assert.True(VirtualFileSystem.Exists(Path.Combine(_root, "Only", "This.asset")));
            Assert.False(VirtualFileSystem.Exists(Path.Combine(_root, "TestGame.project")));
            Assert.Null(VirtualFileSystem.TryOpenRead(Path.Combine(_root, "TestGame.project")));
            Assert.DoesNotContain("Models/Primitives/unit_box.obj", pack.ListFiles());
            ModelData primitive = ModelCache.Load(PrimitiveMeshAssets.EngineKey("unit_box"), _root, out bool cacheHit);
            Assert.False(cacheHit);
            Assert.Equal(36, primitive.Indices.Length);
        }
        finally
        {
            VirtualFileSystem.UnmountAll();
        }
    }

    [Fact]
    public void ListScriptClassNames_FindsBehaviourClasses()
    {
        List<string> names = AssetBundler.ListScriptClassNames(Path.Combine(_root, "Scripts"));
        Assert.Equal(["TestScript"], names);
    }

    [Fact]
    public void GenerateScriptComponents_EmitsComponentPerScript()
    {
        string source = AssetBundler.GenerateScriptComponents([new ScriptClass("TestScript", "global::Game.TestScript"), new ScriptClass("Other", "global::Other")]);
        Assert.Contains("public sealed class TestScriptComponent : global::Engine.Scene.Script", source);
        Assert.Contains("Script = \"TestScript\";", source);
        Assert.Contains("public sealed class OtherComponent : global::Engine.Scene.Script", source);
        Assert.Contains("static () => new global::Game.TestScript()", source);
        Assert.Contains("RegisterGeneratedScripts", source);
    }

    [Fact]
    public void ReadProcessDiagnostics_PreservesWarningsFromBothStreamsWithoutDuplicates()
    {
        const string nullable = "C:/some path/Script.cs(3,8): warning CS8602: Dereference of a possibly null reference. [Game.csproj]";
        const string aot = "ILC : Trim analysis warning IL2026: Warning with project context. [Game.csproj]";
        const string linker = "LINK : fatal error LNK1104: cannot open file 'kernel32.lib'";
        var diagnostics = BuildRunner.ReadProcessDiagnostics($"warning Summary without diagnostic: omitted\n{nullable}\n{aot}\r\n", $"{aot}\n{linker}").ToArray();
        Assert.Equal(new[] { ("warning", nullable), ("warning", aot), ("error", linker) }, diagnostics);
    }

    [Fact]
    public void SanitizeAssemblyName_StripsInvalidCharacters()
    {
        Assert.Equal("My_Game", BuildRunner.SanitizeAssemblyName("My Game!"));
        Assert.Equal("Game123", BuildRunner.SanitizeAssemblyName("123"));
        Assert.Equal("Game", BuildRunner.SanitizeAssemblyName("   "));
    }

    [Fact]
    public void ProjectSettings_BuildSectionRoundTrips()
    {
        string path = Path.Combine(_root, "settings.json");
        ProjectSettings settings = new()
        {
            Build = new EngineBuildProfile
            {
                ProductName = "SpaceGame",
                Version = "2.3.4",
                Platform = "win-x64",
                Mode = "Managed",
                Scenes = ["Scenes/Main.scene", "Scenes/Arena.scene"],
                StartupScene = "Scenes/Arena.scene",
                OutputDirectory = "Artifacts",
            },
        };
        settings.Save(path);
        ProjectSettings loaded = ProjectSettings.Load(path);
        Assert.Equal("SpaceGame", loaded.Build.ProductName);
        Assert.Equal("2.3.4", loaded.Build.Version);
        Assert.Equal("Managed", loaded.Build.Mode);
        Assert.Equal(2, loaded.Build.Scenes.Count);
        Assert.Equal("Scenes/Arena.scene", loaded.Build.StartupScene);
        Assert.Equal("Artifacts", loaded.Build.OutputDirectory);
    }

    private BuildRequest NewRequest(string? startupScene = null, string[]? scenes = null) => new()
    {
        ProjectRoot = _root,
        EngineRoot = _root,
        Profile = new EngineBuildProfile
        {
            ProductName = "TestGame",
            Version = "1.0",
            Scenes = scenes is null ? ["Scenes/Main.scene"] : [.. scenes],
            StartupScene = startupScene ?? string.Empty,
            Mode = "Aot",
        },
    };

    private static byte[] ReadAll(Stream stream)
    {
        using MemoryStream memory = new();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static string Meta(string guid) => $$"""{ "Version": 1, "Guid": "{{guid}}" }""";

    private void WriteFile(string relativePath, string content)
    {
        string fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    private void WriteFile(string relativePath, byte[] content)
    {
        string fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, content);
    }
}
