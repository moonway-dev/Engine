using System.Text;
using Engine.RHI;
using Engine.Shaders;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class ShaderTargetTests : IDisposable
{
    private const string TestShader = """
        struct FrameData
        {
            float4 misc;
        };

        struct MaterialData
        {
            float4 albedo;
        };

        struct ModelConstants
        {
            float4x4 model;
        };

        [[vk::binding(0, 0)]] ConstantBuffer<FrameData> frame;
        [[vk::binding(0, 1)]] ConstantBuffer<MaterialData> material;
        [[vk::binding(1, 1)]] Texture2D albedoTexture;
        [[vk::binding(2, 1)]] SamplerState albedoSampler;
        [[vk::push_constant]] ModelConstants model;

        struct VertexInput
        {
            float3 position : POSITION;
            float2 uv : TEXCOORD0;
            float3 normal : NORMAL;
        };

        struct VertexOutput
        {
            float4 position : SV_Position;
        };

        [shader("vertex")]
        VertexOutput vsMain(VertexInput input)
        {
            VertexOutput output;
            float4 sampled = albedoTexture.SampleLevel(albedoSampler, input.uv, 0.0f);
            float3 offset = frame.misc.xyz + material.albedo.xyz + sampled.xyz + input.normal;
            output.position = mul(model.model, float4(input.position + offset, 1.0f));
            return output;
        }
        """;

    private readonly string _directory;

    public ShaderTargetTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "EngineShaderTargetTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private ShaderCompilationResult Compile(ShaderTargetInfo target)
    {
        string source = Path.Combine(_directory, "Target.slang");
        File.WriteAllText(source, TestShader, Encoding.UTF8);
        SlangShaderCompiler compiler = new(cacheDirectory: Path.Combine(_directory, "Cache"), target: target);
        return compiler.Compile(new ShaderCompilationRequest
        {
            SourcePath = source,
            EntryPoint = "vsMain",
            Stage = ShaderStage.Vertex,
        });
    }

    [Fact]
    public void DxilTargetProducesDxilBytecodeAndRegisters()
    {
        ShaderCompilationResult result = Compile(ShaderTargetInfo.Dxil);
        Assert.Equal(ShaderBytecodeKind.Dxil, result.StageCode.Kind);
        Assert.Equal("DXBC", Encoding.ASCII.GetString(result.StageCode.Bytecode, 0, 4));

        PipelineReflection reflection = result.Reflection;
        DescriptorBinding frame = Set(reflection, 0, "frame");
        DescriptorBinding material = Set(reflection, 1, "material");
        DescriptorBinding texture = Set(reflection, 1, "albedoTexture");
        Assert.Equal(new ShaderRegister(ShaderRegisterClass.ConstantBuffer, 0, 0), frame.Register);
        Assert.Equal(ShaderRegisterClass.ConstantBuffer, material.Register!.Value.Class);
        Assert.Equal(ShaderRegisterClass.ShaderResource, texture.Register!.Value.Class);
        Assert.NotEqual(frame.Register, material.Register);
        Assert.NotEqual(frame.Register, texture.Register);

        PushConstantRange push = Assert.Single(reflection.PushConstants);
        Assert.NotNull(push.Register);
        Assert.False(string.IsNullOrEmpty(push.Name));

        Assert.Equal(["POSITION", "TEXCOORD", "NORMAL"], reflection.Inputs.Select(input => input.Semantic));
        Assert.Equal([0u, 1u, 2u], reflection.Inputs.Select(input => input.Location));
    }

    [Fact]
    public void DxbcTargetProducesDirect3DBytecodeAndRegisters()
    {
        ShaderCompilationResult result = Compile(ShaderTargetInfo.Dxbc);
        Assert.Equal(ShaderBytecodeKind.Dxbc, result.StageCode.Kind);
        Assert.Equal("DXBC", Encoding.ASCII.GetString(result.StageCode.Bytecode, 0, 4));

        PipelineReflection reflection = result.Reflection;
        DescriptorBinding frame = Set(reflection, 0, "frame");
        DescriptorBinding material = Set(reflection, 1, "material");
        DescriptorBinding texture = Set(reflection, 1, "albedoTexture");
        DescriptorBinding sampler = Set(reflection, 1, "albedoSampler");
        Assert.Equal(ShaderRegisterClass.ConstantBuffer, frame.Register!.Value.Class);
        Assert.Equal(ShaderRegisterClass.ConstantBuffer, material.Register!.Value.Class);
        Assert.NotEqual(frame.Register, material.Register);
        Assert.Equal(ShaderRegisterClass.ShaderResource, texture.Register!.Value.Class);
        Assert.Equal(ShaderRegisterClass.Sampler, sampler.Register!.Value.Class);

        PushConstantRange push = Assert.Single(reflection.PushConstants);
        Assert.NotNull(push.Register);
        Assert.Equal(ShaderRegisterClass.ConstantBuffer, push.Register!.Value.Class);
    }

    [Fact]
    public void DxbcComputePreservesStructuredBufferBindings()
    {
        if (!OperatingSystem.IsWindows())
            return;

        string source = Path.Combine(_directory, "Compute.slang");
        File.WriteAllText(source, """
            struct Item { float4 position; float4 color; };
            [[vk::binding(0, 0)]] StructuredBuffer<Item> inputItems;
            [[vk::binding(1, 0)]] RWStructuredBuffer<Item> outputItems;
            [shader("compute")]
            [numthreads(1, 1, 1)]
            void csMain(uint3 id : SV_DispatchThreadID)
            {
                outputItems[id.x] = inputItems[id.x];
            }
            """);
        SlangShaderCompiler compiler = new(cacheDirectory: Path.Combine(_directory, "Cache"), target: ShaderTargetInfo.Dxbc);
        ShaderCompilationResult result = compiler.Compile(new ShaderCompilationRequest
        {
            SourcePath = source,
            EntryPoint = "csMain",
            Stage = ShaderStage.Compute,
        });

        Assert.Equal(ShaderBytecodeKind.Dxbc, result.StageCode.Kind);
        DescriptorBinding input = Set(result.Reflection, 0, "inputItems");
        DescriptorBinding output = Set(result.Reflection, 0, "outputItems");
        Assert.Equal(32u, input.ElementStride);
        Assert.Equal(32u, output.ElementStride);
        Assert.Equal(new ShaderRegister(ShaderRegisterClass.ShaderResource, 0, 0), input.Register);
        Assert.Equal(new ShaderRegister(ShaderRegisterClass.UnorderedAccess, 0, 0), output.Register);
    }

    [Fact]
    public void SpirVTargetKeepsSetLayoutWithoutRegisters()
    {
        ShaderCompilationResult result = Compile(ShaderTargetInfo.SpirV);
        Assert.Equal(ShaderBytecodeKind.SpirV, result.StageCode.Kind);
        Assert.Equal(0x07230203u, BitConverter.ToUInt32(result.StageCode.Bytecode, 0));

        PipelineReflection reflection = result.Reflection;
        DescriptorBinding frame = Set(reflection, 0, "frame");
        DescriptorBinding texture = Set(reflection, 1, "albedoTexture");
        Assert.Equal(0u, frame.Binding);
        Assert.Equal(1u, texture.Binding);
        Assert.Null(frame.Register);
        Assert.Null(texture.Register);
        Assert.Empty(reflection.Inputs);
    }

    [Fact]
    public void DxilAndSpirVShareTheSameDescriptorSets()
    {
        PipelineReflection dxil = Compile(ShaderTargetInfo.Dxil).Reflection;
        PipelineReflection spirv = Compile(ShaderTargetInfo.SpirV).Reflection;
        Assert.Equal(spirv.DescriptorSets.Select(set => set.SetIndex), dxil.DescriptorSets.Select(set => set.SetIndex));
        Assert.Equal(
            spirv.DescriptorSets.SelectMany(set => set.Bindings.Select(binding => (set.SetIndex, binding.Binding, binding.Name))),
            dxil.DescriptorSets.SelectMany(set => set.Bindings.Select(binding => (set.SetIndex, binding.Binding, binding.Name))));
    }

    private static DescriptorBinding Set(PipelineReflection reflection, uint setIndex, string name) =>
        reflection.DescriptorSets.Single(set => set.SetIndex == setIndex).Bindings.Single(binding => binding.Name == name);
}