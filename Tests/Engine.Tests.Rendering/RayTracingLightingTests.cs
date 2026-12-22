using System.Reflection;
using System.Runtime.InteropServices;
using Engine.Backends.Null;
using Engine.Core;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Engine.Shaders;
using Xunit;
using Camera = Engine.Rendering.Camera;

namespace Engine.Tests.Rendering;

public sealed class RayTracingLightingTests
{
    private static string ShaderDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string path = Path.Combine(directory.FullName, "Samples", "Editor", "Shaders");
            if (File.Exists(Path.Combine(path, "PBR.slang")))
                return path;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Editor shaders were not found.");
    }

    private static IEnumerable<uint[]> Instructions(byte[] spirV)
    {
        uint[] words = MemoryMarshal.Cast<byte, uint>(spirV).ToArray();
        for (int offset = 5; offset < words.Length;)
        {
            int count = (int)(words[offset] >> 16);
            Assert.True(count > 0 && offset + count <= words.Length);
            yield return words[offset..(offset + count)];
            offset += count;
        }
    }

    [Theory]
    [InlineData("RtReflections.slang")]
    [InlineData("RtGi.slang")]
    public void HitLightingTracesVisibilityFromRayGenerationWithoutRecursion(string filename)
    {
        string cache = Path.Combine(Path.GetTempPath(), "EngineRtLightingTests", Guid.NewGuid().ToString("N"));
        try
        {
            SlangShaderCompiler compiler = new(cacheDirectory: cache);
            ShaderProgramDescription program = compiler.CompileProgram(Path.Combine(ShaderDirectory(), filename),
                [(ShaderStage.RayGeneration, "rayGen"), (ShaderStage.Miss, "missMain"), (ShaderStage.ClosestHit, "closestHitMain")],
                new Dictionary<string, string?> { ["RT_MATERIAL_TEXTURE_COUNT"] = "12" });
            List<uint[]> instructions = Instructions(program.Stages.Single(stage => stage.Stage == ShaderStage.RayGeneration).Bytecode).ToList();
            Dictionary<uint, uint> constants = instructions.Where(word => (word[0] & 0xffff) == 43 && word.Length == 4)
                .ToDictionary(word => word[2], word => word[3]);
            List<uint[]> traces = instructions.Where(word => (word[0] & 0xffff) == 4445).ToList();
            Assert.Contains(traces, word => constants[word[3]] == MeshRenderingRules.SurfaceRayMask);
            Assert.Contains(traces, word => constants[word[3]] == MeshRenderingRules.ShadowRayMask && constants[word[2]] == 13u);
            Assert.DoesNotContain(Instructions(program.Stages.Single(stage => stage.Stage == ShaderStage.ClosestHit).Bytecode),
                word => (word[0] & 0xffff) == 4445);
            DescriptorSetLayout set = program.Reflection.DescriptorSets.Single(layout => layout.SetIndex == 0);
            uint lightBinding = filename == "RtGi.slang" ? 8u : 5u;
            Assert.Equal(ShaderStages.RayGeneration, Assert.Single(set.Bindings, binding => binding.Binding == lightBinding).Stages);
            Assert.Equal(DescriptorType.StorageBuffer, Assert.Single(set.Bindings, binding => binding.Binding == lightBinding).Type);
            uint gridBinding = filename == "RtGi.slang" ? 10u : 12u;
            Assert.Equal(DescriptorType.UniformBuffer, Assert.Single(set.Bindings, binding => binding.Binding == gridBinding).Type);
            if (filename != "RtGi.slang")
                Assert.Equal(DescriptorType.SampledImage, Assert.Single(set.Bindings, binding => binding.Binding == 10u).Type);
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, true);
        }
    }

    [Theory]
    [InlineData("RtReflections.slang", false)]
    [InlineData("RtReflections.slang", true)]
    [InlineData("RtGi.slang", false)]
    [InlineData("RtGi.slang", true)]
    public void RayGenerationReflectsClusteredLightBindings(string filename, bool dxil)
    {
        string cache = Path.Combine(Path.GetTempPath(), "EngineRtLightingTests", Guid.NewGuid().ToString("N"));
        try
        {
            SlangShaderCompiler compiler = new(cacheDirectory: cache, target: dxil ? ShaderTargetInfo.Dxil : ShaderTargetInfo.SpirV);
            ShaderProgramDescription program = compiler.CompileProgram(Path.Combine(ShaderDirectory(), filename),
                [(ShaderStage.RayGeneration, "rayGen"), (ShaderStage.Miss, "missMain"), (ShaderStage.ClosestHit, "closestHitMain")],
                new Dictionary<string, string?> { ["RT_MATERIAL_TEXTURE_COUNT"] = "12" });
            DescriptorSetLayout set = Assert.Single(program.Reflection.DescriptorSets, layout => layout.SetIndex == 0);
            uint lightBinding = filename == "RtGi.slang" ? 8u : 5u;
            uint gridBinding = filename == "RtGi.slang" ? 10u : 12u;
            DescriptorBinding lights = Assert.Single(set.Bindings, binding => binding.Binding == lightBinding);
            Assert.Equal(DescriptorType.StorageBuffer, lights.Type);
            Assert.Equal(ShaderStages.RayGeneration, lights.Stages);
            Assert.Equal(DescriptorType.UniformBuffer, Assert.Single(set.Bindings, binding => binding.Binding == gridBinding).Type);
            if (dxil)
                Assert.Equal((uint)Marshal.SizeOf<GpuLight>(), lights.ElementStride);
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, true);
        }
    }

    [Theory]
    [InlineData("RtReflections.slang")]
    [InlineData("RtGi.slang")]
    public void HitShadersUseTheCpuSurfaceStrideOnBothTargets(string filename)
    {
        string cache = Path.Combine(Path.GetTempPath(), "EngineRtLightingTests", Guid.NewGuid().ToString("N"));
        try
        {
            ShaderCompilationRequest request = new()
            {
                SourcePath = Path.Combine(ShaderDirectory(), filename),
                EntryPoint = "closestHitMain",
                Stage = ShaderStage.ClosestHit,
            };
            uint expectedStride = (uint)Marshal.SizeOf<RayTracingSurfaceData>();
            SlangShaderCompiler dxil = new(cacheDirectory: cache, target: ShaderTargetInfo.Dxil);
            DescriptorSetLayout hitSet = Assert.Single(dxil.Compile(request).Reflection.DescriptorSets, set => set.SetIndex == 1);
            Assert.Equal(expectedStride, Assert.Single(hitSet.Bindings, binding => binding.Binding == 0).ElementStride);

            SlangShaderCompiler spirv = new(cacheDirectory: cache);
            List<uint[]> instructions = Instructions(spirv.Compile(request).StageCode.Bytecode).ToList();
            const uint opDecorate = 71, opVariable = 59, opTypePointer = 32, opTypeStruct = 30, opTypeRuntimeArray = 29;
            const uint bindingDecoration = 33, descriptorSetDecoration = 34, arrayStrideDecoration = 6;
            uint[] decorations = instructions.Where(word => (word[0] & 0xffff) == opDecorate && word.Length == 4
                && word[2] == bindingDecoration && word[3] == 0).Select(word => word[1]).ToArray();
            uint buffer = Assert.Single(instructions, word => (word[0] & 0xffff) == opDecorate && word.Length == 4
                && word[2] == descriptorSetDecoration && word[3] == 1 && decorations.Contains(word[1]))[1];
            uint pointer = Assert.Single(instructions, word => (word[0] & 0xffff) == opVariable && word[2] == buffer)[1];
            uint block = Assert.Single(instructions, word => (word[0] & 0xffff) == opTypePointer && word[1] == pointer)[3];
            uint array = Assert.Single(instructions, word => (word[0] & 0xffff) == opTypeStruct && word[1] == block)[2];
            Assert.Contains(instructions, word => (word[0] & 0xffff) == opTypeRuntimeArray && word[1] == array);
            Assert.Equal(expectedStride, Assert.Single(instructions, word => (word[0] & 0xffff) == opDecorate && word.Length == 4
                && word[1] == array && word[2] == arrayStrideDecoration)[3]);
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, true);
        }
    }

    [Theory]
    [InlineData(false, false, 4)]
    [InlineData(true, false, 5)]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 1)]
    public void TransparentShaderCannotWriteOpaqueLightingOrMotionAttachments(bool temporal, bool transparent, int expectedOutputs)
    {
        string cache = Path.Combine(Path.GetTempPath(), "EngineRtLightingTests", Guid.NewGuid().ToString("N"));
        try
        {
            SlangShaderCompiler compiler = new(cacheDirectory: cache);
            Dictionary<string, string?> defines = new() { ["SPECULAR_MRT"] = "1", ["RT_SHADOWS"] = "1" };
            if (temporal)
                defines["TEMPORAL_MRT"] = "1";
            if (transparent)
                defines["TRANSPARENT_PASS"] = "1";
            ShaderProgramDescription program = compiler.CompileProgram(Path.Combine(ShaderDirectory(), "PBR.slang"),
                [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], defines);
            List<uint[]> instructions = Instructions(program.Stages.Single(stage => stage.Stage == ShaderStage.Fragment).Bytecode).ToList();
            HashSet<uint> outputs = instructions.Where(word => (word[0] & 0xffff) == 59 && word[3] == 3).Select(word => word[2]).ToHashSet();
            uint[] locations = instructions.Where(word => (word[0] & 0xffff) == 71 && word.Length == 4 && word[2] == 30 && outputs.Contains(word[1]))
                .Select(word => word[3]).Order().ToArray();
            Assert.Equal(Enumerable.Range(0, expectedOutputs).Select(index => (uint)index), locations);
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, true);
        }
    }

    [Theory]
    [InlineData(false, 1f, 1)]
    [InlineData(true, 1f, 0)]
    [InlineData(false, 0.4f, 0)]
    public void TransparentMaterialsStayVisibleButDoNotEnterTheAccelerationStructure(bool transparent, float opacity, int tracedCount)
    {
        using NullDevice device = new();
        (Vertex[] vertices, uint[] indices) = MeshPrimitives.Cube();
        using Mesh mesh = new(device, vertices, indices, "RT material eligibility");
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        Material material = new() { Transparent = transparent, Opacity = opacity };
        RenderItem item = new() { Mesh = mesh, Material = material, Position = new Vector3(0f, 0f, -5f) };
        Dictionary<MeshRenderer, List<RenderItem?>> items = (Dictionary<MeshRenderer, List<RenderItem?>>)typeof(RendererModule)
            .GetField("_sceneItems", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer)!;
        items.Add(new MeshRenderer(), [item]);
        SetField(renderer, "_lastRtMasterEnabled", true);
        List<RayTracingDrawItem> visible = [];
        List<RayTracingDrawItem> traced = [];
        typeof(RendererModule).GetMethod("PrepareSpatialItems", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, null);
        typeof(RendererModule).GetMethod("PrepareViewDrawItems", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(renderer, [visible, traced, new Camera(), new Size2D(640, 480)]);
        Assert.Single(visible);
        Assert.Equal(tracedCount, traced.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GlassPassCompositesAfterLightingWithoutOverwritingDepthOrAuxiliaryAttachments(bool gameView)
    {
        using NullDevice device = new();
        using RenderGraph graph = new(device, new LoggerFactory(new MemoryLogSink()).CreateLogger("RT lighting"));
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        SetField(renderer, "_graph", graph);
        Size2D extent = new(64, 64);
        RenderGraphResource color = graph.DeclareTransientTexture("Lit", new TextureDescription { Extent = extent, Format = TextureFormat.R16G16B16A16Float });
        RenderGraphResource depth = graph.DeclareTransientTexture("Depth", new TextureDescription { Extent = extent, Format = TextureFormat.D32Float });
        RenderGraphResource shadow = graph.DeclareTransientTexture("Shadow", new TextureDescription { Extent = extent, Format = TextureFormat.D32Float });
        RenderGraphPass forward = graph.AddGraphicsPass("Opaque", (_, _) => { });
        graph.WritesColor(forward, color, true);
        graph.WritesDepth(forward, depth, true);
        graph.WritesDepth(forward, shadow, true);
        RenderGraphPass bloom = graph.AddComputePass("Bloom", (_, _) => { });
        graph.ReadsSampled(bloom, color);
        SetField(renderer, gameView ? "_gameForwardPass" : "_forwardPass", forward);
        SetField(renderer, gameView ? "_gameDepth" : "_mainDepth", depth);
        SetField(renderer, gameView ? "_gameShadowDepth" : "_shadowDepth", shadow);
        RenderGraphResource rtVisibility = graph.DeclareTransientTexture("RtVisibility", new TextureDescription { Extent = extent, Format = TextureFormat.R16G16B16A16Float });
        SetField(renderer, "_rtVisibility", rtVisibility);
        SetField(renderer, gameView ? "_gameRtResolvedVisibility" : "_rtResolvedVisibility", rtVisibility);
        using IBuffer lightBuffer = device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Storage, Memory = MemoryUsage.GpuOnly });
        SetField(renderer, "_clusterLightInput", graph.ImportBuffer("Lights", lightBuffer));
        object lists = typeof(RendererModule).GetMethod("AddClusterLightCullPass", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(renderer, [forward, extent, gameView])!;
        SetField(renderer, gameView ? "_gameClusterLists" : "_sceneClusterLists", lists);
        typeof(RendererModule).GetMethod("AddTransparentPass", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(renderer, [gameView, color, bloom]);
        RenderGraphPass glass = graph.Passes.Single(pass => pass.Name.EndsWith("Transparent", StringComparison.Ordinal));
        RenderResourceAccess target = Assert.Single(glass.Accesses, access => access.Usage == ResourceUsageKind.ColorAttachmentWrite);
        Assert.NotSame(color, target.Resource);
        graph.ReadsSampled(bloom, target.Resource);
        RenderGraphPass copy = graph.Passes.Single(pass => pass.Name.EndsWith("TransparencyCopy", StringComparison.Ordinal));
        Assert.Contains(copy.Accesses, access => access.Resource == color && access.Usage == ResourceUsageKind.TransferRead);
        Assert.Contains(copy.Accesses, access => access.Resource == target.Resource && access.Usage == ResourceUsageKind.TransferWrite);
        Assert.False(target.ClearOnLoad);
        Assert.Contains(glass.Accesses, access => access.Resource == depth && access.Usage == ResourceUsageKind.DepthAttachmentRead);
        Assert.DoesNotContain(glass.Accesses, access => access.Usage == ResourceUsageKind.DepthAttachmentWrite);
        Assert.DoesNotContain(glass.Accesses, access => access.Resource == rtVisibility);
        Assert.False(glass.ShouldExecute!());
        List<RayTracingDrawItem> draws = (List<RayTracingDrawItem>)typeof(RendererModule)
            .GetField(gameView ? "_gamePreparedDrawItems" : "_scenePreparedDrawItems", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer)!;
        draws.Add(new RayTracingDrawItem(new RenderItem { Mesh = null!, Material = new Material { Transparent = true } }, null!));
        Assert.True(glass.ShouldExecute!());
        Assert.Equal(new[]
        {
            gameView ? "GameClusteredLighting" : "SceneClusteredLighting",
            "Opaque",
            copy.Name,
            glass.Name,
            gameView ? "GameTransparentColorSprites" : "SceneTransparentColorSprites",
            "Bloom",
        }, graph.Compile().OrderedPasses.Select(pass => pass.Name));
    }

    [Fact]
    public void TransparentMaterialDescriptorUsesItsOwnShaderProgram()
    {
        using NullDevice device = new();
        using MaterialDefaultTextures defaults = MaterialDefaultTextures.Create(device);
        using ISampler sampler = device.CreateSampler(new SamplerDescription());
        using IShaderProgram program = device.CreateShaderProgram(new ShaderProgramDescription { Name = "Glass", Stages = [] });
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        SetField(renderer, "_defaultMaterialTextures", defaults);
        SetField(renderer, "_linearSampler", sampler);
        using Material material = new()
        {
            Transparent = true,
            ParamsBuffer = device.CreateBuffer(new BufferDescription
            {
                Size = (ulong)Marshal.SizeOf<MaterialData>(),
                Usage = BufferUsage.Uniform,
                Memory = MemoryUsage.CpuToGpu,
            }),
        };
        material.TransparentSet = (IDescriptorSet)typeof(RendererModule)
            .GetMethod("CreateTransparentMaterialSet", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, [program, material])!;
        NullDescriptorSet set = Assert.IsType<NullDescriptorSet>(material.TransparentSet);
        Assert.Same(program, set.Program);
        Assert.Equal(1u, set.SetIndex);
        Assert.Null(material.Set);
        Assert.Null(material.RtSet);
    }

    [Theory]
    [InlineData(0f, 1)]
    [InlineData(0.001f, 1)]
    [InlineData(0.004f, 4)]
    [InlineData(1f, 3)]
    public void AtmosphericLightingTracksAverageDirectionalIntensityAndIgnoresLocalLights(float intensity, int directionalCount)
    {
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        renderer.AddLight(Engine.Rendering.Light.Point(Vector3.Zero, Vector3.One, 100));
        typeof(RendererModule).GetMethod("UpdateLights", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, null);
        MethodInfo environment = typeof(RendererModule).GetMethod("EnvironmentLightIntensity", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Equal(0f, (float)environment.Invoke(renderer, null)!);
        for (int index = 0; index < directionalCount; index++)
            renderer.AddLight(Engine.Rendering.Light.Directional(new Vector3(0, -1, 0), Vector3.One, intensity));
        typeof(RendererModule).GetMethod("UpdateLights", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, null);
        Assert.Equal(intensity, (float)environment.Invoke(renderer, null)!, 5);
    }

    [Theory]
    [InlineData(false, 1f, true)]
    [InlineData(true, 1f, true)]
    [InlineData(true, 0.35f, false)]
    [InlineData(false, 0.35f, false)]
    public void TexturedTransparencyCanRenderOpaqueCoverageBeforeGlass(bool transparent, float opacity, bool expected)
    {
        Material material = new() { Transparent = transparent, Opacity = opacity };
        MethodInfo coverage = typeof(RendererModule).GetMethod("RendersOpaqueCoverage", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal(expected, (bool)coverage.Invoke(null, [material])!);
    }

    private static void SetField(RendererModule renderer, string name, object value) =>
        typeof(RendererModule).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(renderer, value);
}
