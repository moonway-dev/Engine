using System.Runtime.InteropServices;
using System.Text;
using Engine.RHI;

namespace Engine.Shaders;

internal static unsafe class HlslCompiler
{
    private const string CompilerLibrary = "d3dcompiler_47.dll";
    private const uint SkipOptimization = 1u << 2;
    private const uint OptimizationLevel0 = 1u << 14;
    private const uint OptimizationLevel3 = 1u << 15;

    [DllImport(CompilerLibrary, EntryPoint = "D3DCompile", ExactSpelling = true)]
    private static extern int D3DCompile(byte* sourceData, nuint sourceSize, string? sourceName, void* defines, void* include,
        string entryPoint, string target, uint flags1, uint flags2, out IntPtr bytecode, out IntPtr errorMessages);

    public static byte[] Compile(string source, string sourceName, ShaderStage stage, string entryPoint, string profile,
        int optimizationLevel)
    {
        if (!OperatingSystem.IsWindows())
            throw new ShaderCompilationException(
                "Direct3D shader bytecode needs the Windows Direct3D compiler; compile this target on Windows.", string.Empty);
        string target = TargetProfile(stage, profile);
        byte[] data = Encoding.UTF8.GetBytes(source);
        IntPtr bytecode = 0;
        IntPtr errorMessages = 0;
        int result;
        try
        {
            fixed (byte* pointer = data)
            {
                result = D3DCompile(pointer, (nuint)data.Length, sourceName, null, null, entryPoint, target,
                    OptimizationFlags(optimizationLevel), 0, out bytecode, out errorMessages);
                if (result < 0 && ReadBlobText(errorMessages).Contains("internal error", StringComparison.OrdinalIgnoreCase))
                {
                    Release(bytecode);
                    Release(errorMessages);
                    result = D3DCompile(pointer, (nuint)data.Length, sourceName, null, null, entryPoint, target,
                        SkipOptimization, 0, out bytecode, out errorMessages);
                }
            }
            if (result < 0 || bytecode == 0)
                throw new ShaderCompilationException(
                    $"Direct3D shader bytecode compilation failed: '{Path.GetFileName(sourceName)}' [{stage} {entryPoint}] for {target}",
                    ReadBlobText(errorMessages));
            return ReadBlobBytes(bytecode);
        }
        finally
        {
            Release(errorMessages);
            Release(bytecode);
        }
    }

    private static string TargetProfile(ShaderStage stage, string profile)
    {
        string suffix = profile.ToLowerInvariant() switch
        {
            var value when value.StartsWith("sm", StringComparison.Ordinal) => value[2..],
            var value when value.Length > 3 && value[2] == '_' => value[2..],
            var value => value,
        };
        if (!suffix.StartsWith('_'))
            suffix = "_" + suffix;
        return stage switch
        {
            ShaderStage.Vertex => "vs" + suffix,
            ShaderStage.Fragment => "ps" + suffix,
            ShaderStage.Compute => "cs" + suffix,
            ShaderStage.Geometry => "gs" + suffix,
            ShaderStage.TessellationControl => "hs" + suffix,
            ShaderStage.TessellationEvaluation => "ds" + suffix,
            _ => throw new ShaderCompilationException(
                $"Stage {stage} has no Direct3D 11 shader profile.", string.Empty),
        };
    }

    private static uint OptimizationFlags(int optimizationLevel) => optimizationLevel switch
    {
        <= 0 => OptimizationLevel0,
        1 => 0,
        2 => OptimizationLevel0 | OptimizationLevel3,
        _ => OptimizationLevel3,
    };

    private static byte* GetBufferPointer(IntPtr blob)
    {
        delegate* unmanaged[Stdcall]<IntPtr, byte*> getBufferPointer =
            (delegate* unmanaged[Stdcall]<IntPtr, byte*>)(*(void***)blob)[3];
        return getBufferPointer(blob);
    }

    private static nuint GetBufferSize(IntPtr blob)
    {
        delegate* unmanaged[Stdcall]<IntPtr, nuint> getBufferSize =
            (delegate* unmanaged[Stdcall]<IntPtr, nuint>)(*(void***)blob)[4];
        return getBufferSize(blob);
    }

    private static void Release(IntPtr blob)
    {
        if (blob == 0)
            return;
        delegate* unmanaged[Stdcall]<IntPtr, uint> release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(void***)blob)[2];
        release(blob);
    }

    private static byte[] ReadBlobBytes(IntPtr blob)
    {
        if (blob == 0)
            return [];
        int size = checked((int)GetBufferSize(blob));
        byte[] result = new byte[size];
        Marshal.Copy((IntPtr)GetBufferPointer(blob), result, 0, size);
        return result;
    }

    private static string ReadBlobText(IntPtr blob)
    {
        if (blob == 0)
            return string.Empty;
        int size = checked((int)GetBufferSize(blob));
        byte[] buffer = new byte[size];
        Marshal.Copy((IntPtr)GetBufferPointer(blob), buffer, 0, size);
        return Encoding.UTF8.GetString(buffer).TrimEnd('\0', '\r', '\n', ' ');
    }
}
