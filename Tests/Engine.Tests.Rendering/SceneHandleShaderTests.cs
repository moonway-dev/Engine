using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Shaders;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class SceneHandleShaderTests
{
    [Fact]
    public void VertexLayoutMatchesPositionAndColor()
    {
        SceneHandleVertex[] vertices = [new(new Vector3(1f, 2f, 3f), new Vector4(4f, 5f, 6f, 7f))];
        Assert.Equal([1f, 2f, 3f, 4f, 5f, 6f, 7f], MemoryMarshal.Cast<SceneHandleVertex, float>(vertices.AsSpan()).ToArray());
    }

    [Theory]
    [InlineData(ShaderBytecodeKind.SpirV, false)]
    [InlineData(ShaderBytecodeKind.SpirV, true)]
    [InlineData(ShaderBytecodeKind.Dxil, false)]
    [InlineData(ShaderBytecodeKind.Dxil, true)]
    [InlineData(ShaderBytecodeKind.Dxbc, false)]
    [InlineData(ShaderBytecodeKind.Dxbc, true)]
    public void CompileSceneHandlesReflectsDrawLayout(ShaderBytecodeKind kind, bool depthTested)
    {
        ShaderTargetInfo target = SlangShaderCompiler.SupportedTargets.Single(candidate => candidate.BytecodeKind == kind);
        string path = Path.Combine("Samples", "Editor", "Shaders", "SceneHandles.slang");
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, path)))
            directory = directory.Parent;
        Assert.NotNull(directory);

        DirectoryInfo cache = Directory.CreateTempSubdirectory("scene-handle-shaders-");
        try
        {
            SlangShaderCompiler compiler = new(cacheDirectory: cache.FullName, target: target);
            ShaderProgramDescription program = compiler.CompileProgram(Path.Combine(directory.FullName, path),
                [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
                new Dictionary<string, string?> { ["HANDLE_DEPTH_TEST"] = depthTested ? "1" : "0" });
            Assert.Equal(2, program.Stages.Count);
            Assert.All(program.Stages, stage => Assert.Equal(kind, stage.Kind));
            Assert.Equal([0u, 1u], program.Reflection.VertexInputs);
            PushConstantRange constants = Assert.Single(program.Reflection.PushConstants);
            Assert.Equal(0u, constants.Offset);
            Assert.Equal(depthTested ? 80u : 64u, constants.Size);
            Assert.Equal(depthTested ? ShaderStages.Vertex | ShaderStages.Fragment : ShaderStages.Vertex, constants.Stages);
            if (!depthTested)
            {
                Assert.Empty(program.Reflection.DescriptorSets);
                return;
            }
            DescriptorSetLayout set = Assert.Single(program.Reflection.DescriptorSets);
            Assert.Equal(0u, set.SetIndex);
            DescriptorBinding depth = Assert.Single(set.Bindings);
            Assert.Equal(0u, depth.Binding);
            Assert.Equal(DescriptorType.SampledImage, depth.Type);
            Assert.Equal(ShaderStages.Fragment, depth.Stages);
        }
        finally
        {
            cache.Delete(recursive: true);
        }
    }
}
