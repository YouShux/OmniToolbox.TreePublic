using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    private sealed unsafe class CASSharpener : IDisposable
    {
        private const string CAS_HLSL = """
            Texture2D<float4> Src : register(t0);
            RWTexture2D<float4> Dst : register(u0);
            cbuffer Params : register(b0) { float Sharp; float Contrast; uint W; uint H; };

            float3 L(int2 p) { return Src.Load(int3(clamp(p, int2(0, 0), int2(W - 1, H - 1)), 0)).rgb; }

            [numthreads(8, 8, 1)]
            void main(uint3 id : SV_DispatchThreadID)
            {
                if (id.x >= W || id.y >= H) return;
                int2 p = int2(id.xy);
                float4 e4 = Src.Load(int3(p, 0));
                float3 a = L(p + int2(-1, -1)), b = L(p + int2(0, -1)), c = L(p + int2(1, -1));
                float3 d = L(p + int2(-1,  0)), e = e4.rgb,              f = L(p + int2(1,  0));
                float3 g = L(p + int2(-1,  1)), h = L(p + int2(0,  1)), i = L(p + int2(1,  1));

                float3 sa = saturate(a), sb = saturate(b), sc = saturate(c), sd = saturate(d), se = saturate(e);
                float3 sf = saturate(f), sg = saturate(g), sh = saturate(h), si = saturate(i);
                float3 mn = min(min(min(sd, se), min(sf, sb)), sh);
                mn += min(mn, min(min(sa, sc), min(sg, si)));
                float3 mx = max(max(max(sd, se), max(sf, sb)), sh);
                mx += max(mx, max(max(sa, sc), max(sg, si)));
                float3 amp = saturate(min(mn, 2.0 - mx) / max(mx, 1e-5));
                amp = rsqrt(max(amp, 1e-5));
                float peak = -3.0 * Contrast + 8.0;
                float3 w = -1.0 / (amp * peak);
                float3 rcpW = 1.0 / (4.0 * w + 1.0);
                float3 o = max(((b + d + f + h) * w + e) * rcpW, 0.0);
                Dst[p] = float4(lerp(e, o, Sharp), e4.a);
            }
            """;

        private const float RAMP_PER_SECOND = 3f;

        private readonly object       resourceGate = new();
        private readonly Task<byte[]> bytecodeTask;

        private ID3D11Device*              device;
        private ID3D11ComputeShader*       shader;
        private ID3D11Buffer*              constants;
        private ID3D11Texture2D*           copyTexture;
        private ID3D11ShaderResourceView*  copySRV;
        private ID3D11UnorderedAccessView* outputUAV;
        private ID3D11Resource*            outputResource;
        private uint                       width;
        private uint                       height;
        private float                      lastSharp = -1f;
        private float                      lastContrast = -1f;
        private uint                       lastCBWidth;
        private uint                       lastCBHeight;
        private float                      currentStrength;
        private long                       lastTick;
        private int                        errors;
        private bool                       disabled;
        private bool                       disposed;

        public Task CompileTask => bytecodeTask;

        public CASSharpener()
        {
            bytecodeTask = Task.Run(() => CompileComputeShader(CAS_HLSL));
        }

        public void Apply
        (
            Texture* outputTexture,
            float    targetStrength
        )
        {
            var now = Stopwatch.GetTimestamp();
            var dt = lastTick == 0L
                ? 0f
                : (float)Math.Min(0.1, (double)(now - lastTick) / Stopwatch.Frequency);
            lastTick = now;

            targetStrength = Math.Clamp(targetStrength, 0f, 1f);
            var step = RAMP_PER_SECOND * dt;
            currentStrength = currentStrength < targetStrength
                ? Math.Min(targetStrength, currentStrength + step)
                : Math.Max(targetStrength, currentStrength - step);

            if (currentStrength <= 0.001f || disabled || disposed || outputTexture == null ||
                !bytecodeTask.IsCompletedSuccessfully || bytecodeTask.Result.Length == 0)
            {
                return;
            }

            lock (resourceGate)
            {
                if (disabled || disposed)
                {
                    return;
                }

                ID3D11Resource* resolved = null;
                ID3D11DeviceContext* context = null;
                try
                {
                    resolved = ResolveResource(outputTexture);
                    if (resolved == null || !EnsureResources(resolved))
                    {
                        return;
                    }

                    device->GetImmediateContext(&context);
                    if (context == null)
                    {
                        return;
                    }

                    var sharp = Math.Clamp(currentStrength * 2f, 0f, 1f);
                    var contrast = Math.Clamp(currentStrength, 0f, 1f);
                    if (sharp != lastSharp || contrast != lastContrast || width != lastCBWidth || height != lastCBHeight)
                    {
                        var cbuf = stackalloc float[4];
                        cbuf[0]          = sharp;
                        cbuf[1]          = contrast;
                        *(uint*)&cbuf[2] = width;
                        *(uint*)&cbuf[3] = height;
                        context->UpdateSubresource((ID3D11Resource*)constants, 0U, null, cbuf, 0U, 0U);
                        lastSharp    = sharp;
                        lastContrast = contrast;
                        lastCBWidth  = width;
                        lastCBHeight = height;
                    }

                    var savedState = default(ComputeState);
                    savedState.Save(context);
                    try
                    {
                        context->CopySubresourceRegion((ID3D11Resource*)copyTexture, 0U, 0U, 0U, 0U, resolved, 0U, null);
                        context->CSSetShader(shader, null, 0U);
                        var srv = copySRV;
                        context->CSSetShaderResources(0U, 1U, &srv);
                        var uav = outputUAV;
                        context->CSSetUnorderedAccessViews(0U, 1U, &uav, null);
                        var cb = constants;
                        context->CSSetConstantBuffers(0U, 1U, &cb);
                        context->Dispatch((width + 7U) / 8U, (height + 7U) / 8U, 1U);
                    }
                    finally
                    {
                        savedState.Restore(context);
                    }
                }
                catch
                {
                    Fail();
                }
                finally
                {
                    if (context != null)
                    {
                        context->Release();
                    }

                    if (resolved != null)
                    {
                        resolved->Release();
                    }
                }
            }
        }

        private bool EnsureResources(ID3D11Resource* resource)
        {
            if (outputResource == resource && copyTexture != null && outputUAV != null)
            {
                return true;
            }

            ID3D11Texture2D* tex2D = null;
            if (Win32.FAILED(resource->QueryInterface(Win32.__uuidof<ID3D11Texture2D>(), (void**)&tex2D)) ||
                tex2D == null)
            {
                return Fail();
            }

            D3D11_TEXTURE2D_DESC desc = default;
            tex2D->GetDesc(&desc);
            tex2D->Release();

            if ((desc.BindFlags & (uint)D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS) == 0)
            {
                return Fail();
            }

            ReleaseTargets();

            if (device == null)
            {
                ID3D11Device* dev = null;
                resource->GetDevice(&dev);
                if (dev == null)
                {
                    return Fail();
                }

                device = dev;
                var bytecode = bytecodeTask.Result;
                fixed (byte* codePtr = bytecode)
                {
                    ID3D11ComputeShader* cs = null;
                    if (Win32.FAILED(device->CreateComputeShader(codePtr, (nuint)bytecode.Length, null, &cs)) ||
                        cs == null)
                    {
                        return Fail();
                    }

                    shader = cs;
                }

                var cbDesc = new D3D11_BUFFER_DESC
                {
                    ByteWidth = 16U,
                    Usage     = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                    BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER
                };
                ID3D11Buffer* cb = null;
                if (Win32.FAILED(device->CreateBuffer(&cbDesc, null, &cb)) || cb == null)
                {
                    return Fail();
                }

                constants = cb;
            }

            var copyDesc = desc;
            copyDesc.BindFlags      = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE;
            copyDesc.Usage          = D3D11_USAGE.D3D11_USAGE_DEFAULT;
            copyDesc.CPUAccessFlags = 0U;
            copyDesc.MiscFlags      = 0U;
            copyDesc.MipLevels      = 1U;
            copyDesc.ArraySize      = 1U;

            ID3D11Texture2D* createdCopy = null;
            if (Win32.FAILED(device->CreateTexture2D(&copyDesc, null, &createdCopy)) || createdCopy == null)
            {
                return Fail();
            }

            copyTexture = createdCopy;

            ID3D11ShaderResourceView* createdSRV = null;
            if (Win32.FAILED(device->CreateShaderResourceView((ID3D11Resource*)createdCopy, null, &createdSRV)) ||
                createdSRV == null)
            {
                return Fail();
            }

            copySRV = createdSRV;

            ID3D11UnorderedAccessView* createdUAV = null;
            if (Win32.FAILED(device->CreateUnorderedAccessView(resource, null, &createdUAV)) ||
                createdUAV == null)
            {
                return Fail();
            }

            outputUAV = createdUAV;
            resource->AddRef();
            outputResource = resource;
            width          = desc.Width;
            height         = desc.Height;
            return true;
        }

        private bool Fail()
        {
            errors++;
            if (errors >= 3)
            {
                disabled = true;
            }

            ReleaseTargets();
            return false;
        }

        private void ReleaseTargets()
        {
            if (outputUAV != null)
            {
                outputUAV->Release();
                outputUAV = null;
            }

            if (copySRV != null)
            {
                copySRV->Release();
                copySRV = null;
            }

            if (copyTexture != null)
            {
                copyTexture->Release();
                copyTexture = null;
            }

            if (outputResource != null)
            {
                outputResource->Release();
                outputResource = null;
            }
        }

        public void Dispose()
        {
            lock (resourceGate)
            {
                if (disposed)
                {
                    return;
                }

                disposed = true;
                disabled = true;
                ReleaseTargets();

                if (constants != null)
                {
                    constants->Release();
                    constants    = null;
                    lastSharp    = -1f;
                    lastContrast = -1f;
                    lastCBWidth  = 0U;
                    lastCBHeight = 0U;
                }

                if (shader != null)
                {
                    shader->Release();
                    shader = null;
                }

                if (device != null)
                {
                    device->Release();
                    device = null;
                }
            }
        }

        private static ID3D11Resource* ResolveResource(Texture* gameTexture)
        {
            if (gameTexture == null || gameTexture->MipRenderTargets == null)
            {
                return null;
            }

            var view = (ID3D11View*)gameTexture->MipRenderTargets->D3D11RenderTargetViewOrDepthStencilView;
            if (view == null)
            {
                return null;
            }

            ID3D11Resource* resource = null;
            view->GetResource(&resource);
            return resource;
        }

        private static byte[] CompileComputeShader(string hlsl)
        {
            ID3DBlob* code = null;
            ID3DBlob* err = null;
            try
            {
                var sourceBytes = Encoding.ASCII.GetBytes(hlsl);
                var entryBytes = Encoding.ASCII.GetBytes("main\0");
                var targetBytes = Encoding.ASCII.GetBytes("cs_5_0\0");

                HRESULT hr;
                fixed (byte* srcPtr = sourceBytes)
                fixed (byte* entryPtr = entryBytes)
                fixed (byte* targetPtr = targetBytes)
                {
                    hr = DirectX.D3DCompile(
                        srcPtr,
                        (nuint)sourceBytes.Length,
                        null,
                        null,
                        null,
                        (sbyte*)entryPtr,
                        (sbyte*)targetPtr,
                        1U << 15,
                        0U,
                        &code,
                        &err);
                }

                if (Win32.FAILED(hr) || code == null)
                {
                    var message = err != null
                        ? new string((sbyte*)err->GetBufferPointer(), 0, (int)err->GetBufferSize())
                        : string.Empty;
                    DalamudServices.PluginLog.Warning($"[FrameOptimization] CAS shader compile failed (0x{hr.Value:X8}): {message}");
                    return [];
                }

                var result = new byte[(int)code->GetBufferSize()];
                new ReadOnlySpan<byte>(code->GetBufferPointer(), result.Length).CopyTo(result);
                return result;
            }
            catch (Exception exception)
            {
                DalamudServices.PluginLog.Warning(exception, "[FrameOptimization] CAS shader compile threw an exception; sharpening disabled.");
                return [];
            }
            finally
            {
                if (code != null)
                {
                    code->Release();
                }

                if (err != null)
                {
                    err->Release();
                }
            }
        }

        private struct ComputeState
        {
            private const int MAX_INSTANCES = 256;

            private ID3D11ComputeShader*       shader;
            private fixed ulong                instances[MAX_INSTANCES];
            private uint                       instanceCount;
            private ID3D11ShaderResourceView*  srv;
            private ID3D11UnorderedAccessView* uav;
            private ID3D11Buffer*              constantBuffer;

            public void Save(ID3D11DeviceContext* context)
            {
                var count = (uint)MAX_INSTANCES;
                fixed (ulong* instPtr = instances)
                fixed (ID3D11ComputeShader** shaderPtr = &shader)
                {
                    context->CSGetShader(shaderPtr, (ID3D11ClassInstance**)instPtr, &count);
                }

                instanceCount = count;
                fixed (ID3D11ShaderResourceView** srvPtr = &srv)
                {
                    context->CSGetShaderResources(0U, 1U, srvPtr);
                }

                fixed (ID3D11UnorderedAccessView** uavPtr = &uav)
                {
                    context->CSGetUnorderedAccessViews(0U, 1U, uavPtr);
                }

                fixed (ID3D11Buffer** cbPtr = &constantBuffer)
                {
                    context->CSGetConstantBuffers(0U, 1U, cbPtr);
                }
            }

            public void Restore(ID3D11DeviceContext* context)
            {
                ID3D11ShaderResourceView* nullSRV = null;
                ID3D11UnorderedAccessView* nullUAV = null;
                context->CSSetShaderResources(0U, 1U, &nullSRV);
                context->CSSetUnorderedAccessViews(0U, 1U, &nullUAV, null);

                fixed (ulong* instPtr = instances)
                {
                    context->CSSetShader(
                        shader,
                        instanceCount != 0U ? (ID3D11ClassInstance**)instPtr : null,
                        instanceCount);

                    var savedSRV = srv;
                    context->CSSetShaderResources(0U, 1U, &savedSRV);
                    var savedUAV = uav;
                    context->CSSetUnorderedAccessViews(0U, 1U, &savedUAV, null);
                    var savedCB = constantBuffer;
                    context->CSSetConstantBuffers(0U, 1U, &savedCB);

                    if (shader != null)
                    {
                        shader->Release();
                    }

                    for (var index = 0U; index < instanceCount; index++)
                    {
                        if (instPtr[index] != 0UL)
                        {
                            ((ID3D11ClassInstance*)instPtr[index])->Release();
                        }
                    }
                }

                if (srv != null)
                {
                    srv->Release();
                }

                if (uav != null)
                {
                    uav->Release();
                }

                if (constantBuffer != null)
                {
                    constantBuffer->Release();
                }

                this = default;
            }
        }
    }
}
