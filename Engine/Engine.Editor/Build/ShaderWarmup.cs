using System.Globalization;
using Engine.Rendering;
using Engine.RHI;
using Engine.Shaders;
using Engine.UI;

namespace Engine.Editor.Build;

public static class ShaderWarmup
{
    private static readonly int[] ReflectionCapacities = [18, 42, 84, 153, 306, 612, 1536];

    public sealed record WarmupResult(int Compiled, int Failed, List<string> Failures);

    public static WarmupResult CompileAll(SlangShaderCompiler compiler, string shaderDirectory, string uiShaderDirectory, Action<string>? log = null)
    {
        int compiled = 0;
        int failed = 0;
        List<string> failures = [];

        void Compile(string source, (ShaderStage Stage, string EntryPoint)[] entries, IReadOnlyDictionary<string, string?>? defines = null, string? directory = null, bool required = false)
        {
            try
            {
                compiler.CompileProgram(Path.Combine(directory ?? shaderDirectory, source), entries, defines);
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
            return defines;
        }

        (ShaderStage, string)[] vsPs = [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")];
        (ShaderStage, string)[] cs = [(ShaderStage.Compute, "csMain")];
        (ShaderStage, string)[] raySet = [(ShaderStage.RayGeneration, "rayGen"), (ShaderStage.Miss, "missMain"), (ShaderStage.ClosestHit, "closestHitMain")];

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
        Compile("Sky.slang", vsPs);
        Compile("Clouds.slang", vsPs);
        Compile("Bloom.slang", cs);
        Compile("IBLBake.slang", cs);
        Compile("TemporalResolve.slang", cs);
        Compile("TemporalResolve.slang", cs, new Dictionary<string, string?> { ["RT_GI_DENOISE"] = "1" });
        Compile("SSGI.slang", cs);
        Compile("GIComposite.slang", cs);
        Compile("TemporalResolve.slang", cs, new Dictionary<string, string?> { ["RT_REFLECTION_DENOISE"] = "1" });
        Compile("Splash.slang", vsPs, required: true);
        Compile("UiComposite.slang", vsPs, directory: uiShaderDirectory, required: true);
        for (byte shader = 0; shader < NoesisShaderTables.ShaderCount; shader++)
            Compile("Noesis.slang", vsPs, NoesisShaderTables.GetDefines(shader), uiShaderDirectory, required: true);
        foreach (bool temporal in new[] { false, true })
        {
            foreach (bool rt in new[] { false, true })
            {
                Dictionary<string, string?> defines = DefineCombo(temporal, rt);
                Compile("PBR.slang", vsPs, defines);
                defines["TRANSPARENT_PASS"] = "1";
                Compile("PBR.slang", vsPs, defines);
            }
        }

        Compile("RtPrepass.slang", vsPs);
        Compile("RtPrepass.slang", vsPs, new Dictionary<string, string?> { ["RT_GI_SURFACE"] = "1" }, required: true);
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
                Compile("PBR.slang", vsPs, defines);
                defines["TRANSPARENT_PASS"] = "1";
                Compile("PBR.slang", vsPs, defines);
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
        }

        if (failed > 0)
        {
            foreach (string failure in failures.Take(6))
                log?.Invoke($"warning: shader warmup {failure}");
        }
        return new WarmupResult(compiled, failed, failures);
    }
}
