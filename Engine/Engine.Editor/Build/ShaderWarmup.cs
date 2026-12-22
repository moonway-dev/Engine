using System.Globalization;
using Engine.Core;
using Engine.Rendering;
using Engine.RHI;
using Engine.Shaders;

namespace Engine.Editor.Build;

public static class ShaderWarmup
{
    private static readonly int[] ReflectionCapacities = [18, 42, 84, 120, 153, 306, 612, 1536];

    public sealed record WarmupResult(int Compiled, int Failed, List<string> Failures);

    public static WarmupResult CompileProjectShaders(SlangShaderCompiler compiler, string projectRoot, string engineShaderDirectory, Action<string>? log = null)
    {
        int compiled = 0;
        int failed = 0;
        List<string> failures = [];
        if (!Directory.Exists(projectRoot))
            return new WarmupResult(0, 0, failures);
        List<string> includeDirectories = [engineShaderDirectory, Path.GetFullPath(projectRoot)];
        foreach (string file in ProjectFiles.EnumerateFiles(projectRoot, null).Where(file => Path.GetExtension(file).Equals(".slang", StringComparison.OrdinalIgnoreCase)))
        {
            string? directory = Path.GetDirectoryName(file);
            if (directory is not null && !includeDirectories.Contains(directory, StringComparer.OrdinalIgnoreCase))
                includeDirectories.Add(directory);
        }
        foreach (string file in ProjectFiles.EnumerateFiles(projectRoot).Where(file => Path.GetExtension(file).Equals(".slang", StringComparison.OrdinalIgnoreCase)))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}Cache{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || file.Contains($"{Path.DirectorySeparatorChar}Builds{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;
            PostProcessShaderInfo info;
            try
            {
                info = PostProcessShaderInfo.Parse(File.ReadAllText(file), Path.GetFileName(file));
            }
            catch (IOException)
            {
                continue;
            }
            if (!info.HasHeader)
                continue;
            try
            {
                compiler.CompileProgram(file,
                    [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
                    programName: Path.GetFileNameWithoutExtension(file),
                    options: new ShaderCompilationOptions { IncludeDirectories = includeDirectories });
                compiled++;
            }
            catch (Exception exception) when (exception is ShaderCompilationException or FileNotFoundException or NotSupportedException or InvalidOperationException)
            {
                failed++;
                failures.Add($"{Path.GetFileName(file)}: {exception.Message.Split('\n')[0]}");
            }
        }
        if (compiled > 0 || failed > 0)
            log?.Invoke($"project shaders: {compiled} effect variant(s) compiled, {failed} failed");
        return new WarmupResult(compiled, failed, failures);
    }

    public static WarmupResult CompileAll(SlangShaderCompiler compiler, string shaderDirectory, string uiShaderDirectory, Action<string>? log = null) =>
        CompileAll(compiler.Target.BytecodeKind, shaderDirectory, uiShaderDirectory,
            (source, entries, defines) => compiler.CompileProgram(source, entries, defines), log);

    internal static WarmupResult CompileAll(ShaderBytecodeKind target, string shaderDirectory, string uiShaderDirectory,
        Action<string, (ShaderStage Stage, string EntryPoint)[], IReadOnlyDictionary<string, string?>?> compileProgram, Action<string>? log = null)
    {
        int compiled = 0;
        int failed = 0;
        List<string> failures = [];

        void Compile(string source, (ShaderStage Stage, string EntryPoint)[] entries, IReadOnlyDictionary<string, string?>? defines = null, string? directory = null, bool required = false)
        {
            try
            {
                compileProgram(Path.Combine(directory ?? shaderDirectory, source), entries, defines);
                compiled++;
            }
            catch (Exception exception) when (exception is ShaderCompilationException or FileNotFoundException or NotSupportedException or InvalidOperationException)
            {
                if (required)
                    throw new InvalidOperationException($"Required shader '{source}' failed to compile: {exception.Message}", exception);
                failed++;
                failures.Add($"{source}: {exception.Message.Split('\n')[0]}");
            }
        }

        Dictionary<string, string?> DefineCombo(bool temporal, bool rt)
        {
            Dictionary<string, string?> defines = [];
            if (temporal)
                defines["TEMPORAL_MRT"] = "1";
            if (rt)
                defines["SPECULAR_MRT"] = "1";
            defines["SSR_MRT"] = "1";
            return defines;
        }

        (ShaderStage, string)[] vsPs = [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")];
        (ShaderStage, string)[] vgVsPs = [(ShaderStage.Vertex, "vsVg"), (ShaderStage.Fragment, "psMain")];
        (ShaderStage, string)[] cs = [(ShaderStage.Compute, "csMain")];
        (ShaderStage, string)[] raySet = [(ShaderStage.RayGeneration, "rayGen"), (ShaderStage.Miss, "missMain"), (ShaderStage.ClosestHit, "closestHitMain")];

        void CompilePbr(Dictionary<string, string?> defines)
        {
            Compile("PBR.slang", vsPs, defines);
            Compile("PBR.slang", vsPs, new Dictionary<string, string?>(defines) { ["MESH_INSTANCING"] = "1" }, required: true);
            Compile("TerrainFoliage.slang", vsPs, defines, required: true);
            Compile("PBR.slang", vgVsPs, new Dictionary<string, string?>(defines) { ["VIRTUALIZED_GEOMETRY"] = "1" }, required: true);
            Compile("PBR.slang", vsPs, new Dictionary<string, string?>(defines) { ["TRANSPARENT_PASS"] = "1" });
            if (defines.ContainsKey("TEMPORAL_MRT"))
            {
                Dictionary<string, string?> ssgi = new(defines) { ["SSGI_MRT"] = "1" };
                Compile("PBR.slang", vsPs, ssgi);
                Compile("PBR.slang", vsPs, new Dictionary<string, string?>(ssgi) { ["MESH_INSTANCING"] = "1" }, required: true);
                Compile("TerrainFoliage.slang", vsPs, ssgi, required: true);
                Compile("PBR.slang", vgVsPs, new Dictionary<string, string?>(ssgi) { ["VIRTUALIZED_GEOMETRY"] = "1" }, required: true);
            }
        }

        log?.Invoke("shaders: compiling pipeline variants…");
        Compile("Shadow.slang", vsPs);
        Compile("Tonemap.slang", vsPs);
        foreach (string entry in new[] { "fxaaMain", "blendMain", "smaaResolveMain" })
            Compile("Antialiasing.slang", [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, entry)], required: true);
        foreach (SmaaQuality quality in Enum.GetValues<SmaaQuality>())
        {
            Dictionary<string, string?> defines = new() { ["SMAA_QUALITY"] = ((int)quality).ToString(CultureInfo.InvariantCulture) };
            foreach (string entry in new[] { "edgesMain", "weightsMain" })
                Compile("Antialiasing.slang", [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, entry)], defines, required: true);
        }
        Compile("DebugLines.slang", vsPs);
        Compile("WorldUi.slang", vsPs);
        Compile("Sprite.slang", vsPs, required: true);
        Compile("Sky.slang", vsPs);
        Compile("ParticleBillboard.slang", vsPs, required: true);
        Compile("ParticleTrail.slang", vsPs, required: true);
        Compile("ParticleMesh.slang", vsPs, required: true);
        Compile("ParticleMotion.slang", vsPs, required: true);
        foreach (bool rt in new[] { false, true })
        {
            Dictionary<string, string?> decalDefines = new() { ["DECAL_RT"] = rt ? "1" : "0" };
            Compile("Decal.slang", vsPs, decalDefines, required: true);
            Compile("DecalTrail.slang", vsPs, decalDefines, required: true);
        }
        Compile("DecalSurface.slang", vsPs, required: true);
        foreach (string entry in new[] { "vsMain", "vsMesh", "vsTrail" })
            Compile("ParticleShadow.slang", [(ShaderStage.Vertex, entry), (ShaderStage.Fragment, "psMain")], required: true);
        Compile("Skinning.slang", [(ShaderStage.Compute, "csMain")], required: true);
        Compile("ClusterSkinning.slang", cs, required: true);
        Compile("Clouds.slang", vsPs, required: true);
        Compile("Clouds.slang", [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "compositeMain")], required: true);
        Compile("Bloom.slang", cs);
        Compile("IBLBake.slang", cs);
        Compile("ClusteredLightCull.slang", cs, required: true);
        Compile("TemporalResolve.slang", cs);
        Compile("TemporalResolve.slang", cs, new Dictionary<string, string?> { ["RT_GI_DENOISE"] = "1" });
        Compile("SSGI.slang", cs);
        Compile("SSR.slang", cs);
        Compile("SSAO.slang", cs);
        Compile("AoTemporal.slang", cs);
        Compile("AoSpatial.slang", cs);
        Compile("AoComposite.slang", cs);
        Compile("SsgiResolve.slang", cs);
        Compile("GIComposite.slang", cs);
        Compile("TemporalResolve.slang", cs, new Dictionary<string, string?> { ["RT_REFLECTION_DENOISE"] = "1" });
        Compile("UiComposite.slang", vsPs, directory: uiShaderDirectory, required: true);
        foreach (bool temporal in new[] { false, true })
        {
            foreach (bool rt in new[] { false, true })
            {
                Dictionary<string, string?> defines = DefineCombo(temporal, rt);
                CompilePbr(defines);
            }
        }

        if (target != ShaderBytecodeKind.Dxbc)
        {
            foreach (string entry in new[] { "motionMain", "rayGuidesMain", "reactiveMaskMain", "fallbackMain" })
                Compile("TemporalInputs.slang", [(ShaderStage.Compute, entry)], required: true);
            Compile("RtShadingVertices.slang", [(ShaderStage.Compute, "csMain")], required: true);
            Compile("RtPrepass.slang", vsPs);
            Compile("RtPrepass.slang", vsPs, new Dictionary<string, string?> { ["RT_GI_SURFACE"] = "1" }, required: true);
            Compile("TerrainFoliagePrepass.slang", vsPs, required: true);
            Compile("TerrainFoliagePrepass.slang", vsPs, new Dictionary<string, string?> { ["RT_GI_SURFACE"] = "1" }, required: true);
            Compile("RtPrepass.slang", vgVsPs, new Dictionary<string, string?> { ["VIRTUALIZED_GEOMETRY"] = "1" }, required: true);
            Compile("RtPrepass.slang", vgVsPs, new Dictionary<string, string?>
            {
                ["VIRTUALIZED_GEOMETRY"] = "1",
                ["RT_GI_SURFACE"] = "1",
            }, required: true);
            Compile("RtShadows.slang", raySet);
            Compile("RtFilter.slang", cs);
            Compile("RtTemporal.slang", cs);
            Compile("RtComposite.slang", cs);
            foreach (bool temporal in new[] { false, true })
            {
                foreach (bool rt in new[] { false, true })
                {
                    Dictionary<string, string?> defines = DefineCombo(temporal, rt);
                    defines["RT_SHADOWS"] = "1";
                    CompilePbr(defines);
                }
            }
            foreach (int capacity in ReflectionCapacities)
            {
                Dictionary<string, string?> materialDefines = new()
                {
                    ["RT_MATERIAL_TEXTURE_COUNT"] = capacity.ToString(System.Globalization.CultureInfo.InvariantCulture),
                };
                Compile("RtReflections.slang", raySet, materialDefines);
                Compile("RtGi.slang", raySet, materialDefines);
                Compile("RTAO.slang", raySet, materialDefines);
            }
        }

        if (failed > 0)
        {
            foreach (string failure in failures.Take(6))
                log?.Invoke($"warning: shader warmup {failure}");
        }
        return new WarmupResult(compiled, failed, failures);
    }
}
