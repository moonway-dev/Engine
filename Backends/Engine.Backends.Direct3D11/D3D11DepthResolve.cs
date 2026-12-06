using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;

namespace Engine.Backends.Direct3D11;

internal sealed unsafe class D3D11DepthResolve : IDisposable
{
    private const string Source = """
        Texture2DMS<float> depthSource : register(t0);

        struct Output
        {
            float4 position : SV_Position;
        };

        Output vsMain(uint id : SV_VertexID)
        {
            Output output;
            float2 uv = float2((id << 1) & 2, id & 2);
            output.position = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
            return output;
        }

        float psMain(Output input) : SV_Depth
        {
            return depthSource.Load(int2(input.position.xy), 0);
        }
        """;

    private readonly D3D11Device _device;
    private readonly ComPtr<ID3D11VertexShader> _vertexShader;
    private readonly ComPtr<ID3D11PixelShader> _pixelShader;
    private readonly ComPtr<ID3D11DepthStencilState> _depthState;
    private bool _disposed;

    public D3D11DepthResolve(D3D11Device device)
    {
        _device = device;
        byte[] vertex = Compile("vsMain", "vs_5_0");
        byte[] pixel = Compile("psMain", "ps_5_0");
        fixed (byte* pointer = vertex)
        {
            ID3D11VertexShader* vertexPointer = null;
            D3D11Map.Throw(device.DevicePointer->CreateVertexShader(pointer, (nuint)vertex.Length, (ID3D11ClassLinkage*)null, &vertexPointer),
                "CreateVertexShader (depth resolve)");
            _vertexShader.Handle = vertexPointer;
        }
        fixed (byte* pointer = pixel)
        {
            ID3D11PixelShader* pixelPointer = null;
            D3D11Map.Throw(device.DevicePointer->CreatePixelShader(pointer, (nuint)pixel.Length, (ID3D11ClassLinkage*)null, &pixelPointer),
                "CreatePixelShader (depth resolve)");
            _pixelShader.Handle = pixelPointer;
        }
        DepthStencilDesc depth = new()
        {
            DepthEnable = true,
            DepthWriteMask = DepthWriteMask.All,
            DepthFunc = ComparisonFunc.Always,
        };
        ID3D11DepthStencilState* state = null;
        D3D11Map.Throw(device.DevicePointer->CreateDepthStencilState(&depth, &state), "CreateDepthStencilState (depth resolve)");
        _depthState.Handle = state;
    }

    public void Resolve(D3D11Texture source, D3D11Texture destination)
    {
        if (source.SampleCount <= 1)
            throw new D3D11Exception("Depth resolve requires a multisampled source texture.");
        ID3D11DeviceContext1* context = _device.ContextPointer;
        ID3D11ShaderResourceView* view = source.ShaderResourceView;
        context->PSSetShaderResources(0, 1, &view);
        context->OMSetRenderTargets(0, (ID3D11RenderTargetView**)null, destination.DepthStencilView);
        context->VSSetShader(_vertexShader.Handle, (ID3D11ClassInstance**)null, 0);
        context->PSSetShader(_pixelShader.Handle, (ID3D11ClassInstance**)null, 0);
        context->IASetInputLayout((ID3D11InputLayout*)null);
        context->IASetPrimitiveTopology(D3DPrimitiveTopology.D3DPrimitiveTopologyTrianglelist);
        context->OMSetBlendState((ID3D11BlendState*)null, (float*)null, uint.MaxValue);
        context->OMSetDepthStencilState(_depthState.Handle, 0);
        context->RSSetState((ID3D11RasterizerState*)null);
        Silk.NET.Direct3D11.Viewport viewport = new()
        {
            TopLeftX = 0,
            TopLeftY = 0,
            Width = destination.Width,
            Height = destination.Height,
            MinDepth = 0,
            MaxDepth = 1,
        };
        context->RSSetViewports(1, &viewport);
        context->Draw(3, 0);
        ID3D11ShaderResourceView* nullView = null;
        context->PSSetShaderResources(0, 1, &nullView);
        context->OMSetRenderTargets(0, (ID3D11RenderTargetView**)null, null);
    }

    private static byte[] Compile(string entryPoint, string profile)
    {
        byte[] source = Encoding.UTF8.GetBytes(Source);
        IntPtr bytecode = 0;
        IntPtr errors = 0;
        int result;
        fixed (byte* pointer = source)
        {
            result = D3DCompile(pointer, (nuint)source.Length, "DepthResolve", null, null, entryPoint, profile,
                1u << 15, 0, out bytecode, out errors);
        }
        try
        {
            if (result < 0 || bytecode == 0)
                throw new D3D11Exception($"Depth resolve shader compilation failed for {profile}: {ReadText(errors)}");
            int size = checked((int)GetBufferSize(bytecode));
            byte[] data = new byte[size];
            Marshal.Copy((IntPtr)GetBufferPointer(bytecode), data, 0, size);
            return data;
        }
        finally
        {
            Release(errors);
            Release(bytecode);
        }
    }

    [DllImport("d3dcompiler_47.dll", EntryPoint = "D3DCompile", ExactSpelling = true)]
    private static extern int D3DCompile(byte* sourceData, nuint sourceSize, string? sourceName, void* defines, void* include,
        string entryPoint, string target, uint flags1, uint flags2, out IntPtr bytecode, out IntPtr errorMessages);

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

    private static string ReadText(IntPtr blob)
    {
        if (blob == 0)
            return string.Empty;
        int size = checked((int)GetBufferSize(blob));
        byte[] buffer = new byte[size];
        Marshal.Copy((IntPtr)GetBufferPointer(blob), buffer, 0, size);
        return Encoding.UTF8.GetString(buffer).TrimEnd('\0');
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _depthState.Dispose();
        _pixelShader.Dispose();
        _vertexShader.Dispose();
    }
}
