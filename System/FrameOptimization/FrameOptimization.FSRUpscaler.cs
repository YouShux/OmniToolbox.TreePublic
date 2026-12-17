using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using OmenTools;
using OmenTools.Interop.Game.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D_SRV_DIMENSION;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.D3D11_COMPARISON_FUNC;
using static TerraFX.Interop.DirectX.D3D11_CPU_ACCESS_FLAG;
using static TerraFX.Interop.DirectX.D3D11_FEATURE;
using static TerraFX.Interop.DirectX.D3D11_FILTER;
using static TerraFX.Interop.DirectX.D3D11_FORMAT_SUPPORT2;
using static TerraFX.Interop.DirectX.D3D11_MAP;
using static TerraFX.Interop.DirectX.D3D11_TEXTURE_ADDRESS_MODE;
using static TerraFX.Interop.DirectX.D3D11_UAV_DIMENSION;
using static TerraFX.Interop.DirectX.D3D11_USAGE;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;
using KernelContext = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Context;
using KernelTexture = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    private static class FSRShaderBundle
    {
        private const string RESOURCE_NAME = "OmniToolbox.FrameOptimization.fsr31_cs50.bin";
        private const uint   BUNDLE_MAGIC  = 0x33525346U;

        public enum BindingKind : byte
        {
            SRV     = 1,
            UAV     = 2,
            CBuffer = 3,
            Sampler = 4
        }

        public readonly record struct ResourceBinding
        (
            BindingKind Kind,
            byte        Slot,
            string      Name
        );

        public sealed record ShaderEntry
        (
            byte[]            Bytecode,
            ResourceBinding[] Bindings
        );

        private static readonly object                          Gate = new();
        private static Dictionary<string, ShaderEntry>?         cached;

        public static Dictionary<string, ShaderEntry> Load()
        {
            lock (Gate)
            {
                if (cached is not null)
                {
                    return cached;
                }

                using var rawStream = typeof(FrameOptimization).Assembly.GetManifestResourceStream(RESOURCE_NAME)
                    ?? throw new InvalidOperationException($"Missing embedded shader bundle '{RESOURCE_NAME}'.");
                using var brotli = new BrotliStream(rawStream, CompressionMode.Decompress);
                using var memory = new MemoryStream();
                brotli.CopyTo(memory);
                memory.Position = 0;

                using var reader = new BinaryReader(memory);
                var magic = reader.ReadUInt32();
                var version = reader.ReadUInt16();
                if (magic != BUNDLE_MAGIC || version != 1)
                {
                    throw new InvalidDataException($"Unexpected FSR shader bundle header (0x{magic:X8}, v{version}).");
                }

                var count = reader.ReadUInt16();
                var map = new Dictionary<string, ShaderEntry>(count, StringComparer.Ordinal);
                for (var index = 0; index < count; index++)
                {
                    var name = reader.ReadString();
                    var bindCount = reader.ReadUInt16();
                    var bindings = new ResourceBinding[bindCount];
                    for (var b = 0; b < bindCount; b++)
                    {
                        var kind = (BindingKind)reader.ReadByte();
                        var slot = reader.ReadByte();
                        var sym = reader.ReadString();
                        bindings[b] = new(kind, slot, sym);
                    }

                    var codeLen = reader.ReadInt32();
                    var code = reader.ReadBytes(codeLen);
                    map[name] = new(code, bindings);
                }

                cached = map;
                return map;
            }
        }
    }

    private static unsafe class FSRD3D11
    {
        public const uint BIND_SRV_AND_UAV = (uint)(D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS);

        public static D3D11_TEXTURE2D_DESC GetDesc(ID3D11Texture2D* texture)
        {
            D3D11_TEXTURE2D_DESC desc = default;
            texture->GetDesc(&desc);
            return desc;
        }

        public static void Release<T>(T* comObj) where T : unmanaged, IUnknown.Interface
        {
            if (comObj != null)
            {
                comObj->Release();
            }
        }

        public static ID3D11Texture2D* CreateTexture
        (
            ID3D11Device* device,
            uint          width,
            uint          height,
            DXGI_FORMAT   format,
            uint          mips,
            uint          bind,
            void*         initialData = null,
            uint          pitch       = 0U,
            uint          miscFlags   = 0U
        )
        {
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width      = Math.Max(1U, width),
                Height     = Math.Max(1U, height),
                MipLevels  = mips,
                ArraySize  = 1U,
                Format     = format,
                SampleDesc = new DXGI_SAMPLE_DESC(1U, 0U),
                BindFlags  = bind,
                MiscFlags  = miscFlags
            };
            var sub = new D3D11_SUBRESOURCE_DATA
            {
                pSysMem     = initialData,
                SysMemPitch = pitch
            };
            ID3D11Texture2D* tex = null;
            var hr = device->CreateTexture2D(&desc, initialData == null ? null : &sub, &tex);
            if (Win32.FAILED(hr) || tex == null)
            {
                throw new InvalidOperationException($"CreateTexture2D({format}, {width}x{height}) failed: 0x{hr.Value:X8}");
            }

            return tex;
        }

        public static ID3D11ShaderResourceView* CreateSRV
        (
            ID3D11Device* device,
            void*         resource,
            DXGI_FORMAT   format = DXGI_FORMAT_UNKNOWN
        )
        {
            var desc = new D3D11_SHADER_RESOURCE_VIEW_DESC
            {
                Format        = format,
                ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D
            };
            desc.Texture2D.MipLevels = uint.MaxValue;
            ID3D11ShaderResourceView* srv = null;
            var hr = device->CreateShaderResourceView((ID3D11Resource*)resource, format == DXGI_FORMAT_UNKNOWN ? null : &desc, &srv);
            if (Win32.FAILED(hr) || srv == null)
            {
                throw new InvalidOperationException($"CreateShaderResourceView({format}) failed: 0x{hr.Value:X8}");
            }

            return srv;
        }

        public static ID3D11UnorderedAccessView* CreateUAV
        (
            ID3D11Device* device,
            void*         resource,
            DXGI_FORMAT   format,
            uint          mipSlice = 0U
        )
        {
            var desc = new D3D11_UNORDERED_ACCESS_VIEW_DESC
            {
                Format        = format,
                ViewDimension = D3D11_UAV_DIMENSION_TEXTURE2D
            };
            desc.Texture2D.MipSlice = mipSlice;
            ID3D11UnorderedAccessView* uav = null;
            var hr = device->CreateUnorderedAccessView((ID3D11Resource*)resource, &desc, &uav);
            if (Win32.FAILED(hr) || uav == null)
            {
                throw new InvalidOperationException($"CreateUnorderedAccessView({format}) failed: 0x{hr.Value:X8}");
            }

            return uav;
        }

        public static ID3D11Buffer* CreateDynamicConstantBuffer
        (
            ID3D11Device* device,
            uint          byteSize
        )
        {
            var desc = new D3D11_BUFFER_DESC
            {
                ByteWidth      = (byteSize + 15U) & ~15U,
                Usage          = D3D11_USAGE_DYNAMIC,
                BindFlags      = (uint)D3D11_BIND_CONSTANT_BUFFER,
                CPUAccessFlags = (uint)D3D11_CPU_ACCESS_WRITE
            };
            ID3D11Buffer* cb = null;
            var hr = device->CreateBuffer(&desc, null, &cb);
            if (Win32.FAILED(hr) || cb == null)
            {
                throw new InvalidOperationException($"CreateBuffer({byteSize}) failed: 0x{hr.Value:X8}");
            }

            return cb;
        }

        public static ID3D11SamplerState* CreateClampedSampler
        (
            ID3D11Device* device,
            bool          linear
        )
        {
            var desc = new D3D11_SAMPLER_DESC
            {
                Filter         = linear ? D3D11_FILTER_MIN_MAG_MIP_LINEAR : D3D11_FILTER_MIN_MAG_MIP_POINT,
                AddressU       = D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressV       = D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressW       = D3D11_TEXTURE_ADDRESS_CLAMP,
                MaxAnisotropy  = 1U,
                ComparisonFunc = D3D11_COMPARISON_NEVER,
                MaxLOD         = float.MaxValue
            };
            ID3D11SamplerState* sampler = null;
            var hr = device->CreateSamplerState(&desc, &sampler);
            if (Win32.FAILED(hr) || sampler == null)
            {
                throw new InvalidOperationException($"CreateSamplerState failed: 0x{hr.Value:X8}");
            }

            return sampler;
        }

        public static ID3D11ComputeShader* CreateComputeShader
        (
            ID3D11Device* device,
            byte[]        bytecode,
            string        passName
        )
        {
            ID3D11ComputeShader* shader = null;
            HRESULT hr;
            fixed (byte* ptr = bytecode)
            {
                hr = device->CreateComputeShader(ptr, (nuint)bytecode.Length, null, &shader);
            }

            if (Win32.FAILED(hr) || shader == null)
            {
                throw new InvalidOperationException($"CreateComputeShader({passName}) failed: 0x{hr.Value:X8}");
            }

            return shader;
        }

        public static void UploadConstantBuffer<T>
        (
            ID3D11DeviceContext* context,
            ID3D11Buffer*        buffer,
            in T                 value
        ) where T : unmanaged
        {
            D3D11_MAPPED_SUBRESOURCE mapped = default;
            var hr = context->Map((ID3D11Resource*)buffer, 0U, D3D11_MAP_WRITE_DISCARD, 0U, &mapped);
            if (Win32.FAILED(hr))
            {
                throw new InvalidOperationException($"Map constant buffer failed: 0x{hr.Value:X8}");
            }

            *(T*)mapped.pData = value;
            context->Unmap((ID3D11Resource*)buffer, 0U);
        }

        public static DXGI_FORMAT ReadableDepthOrColorFormat(DXGI_FORMAT format) => format switch
        {
            DXGI_FORMAT_R24G8_TYPELESS    => DXGI_FORMAT_R24_UNORM_X8_TYPELESS,
            DXGI_FORMAT_R32G8X24_TYPELESS => DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS,
            DXGI_FORMAT_R32_TYPELESS      => DXGI_FORMAT_R32_FLOAT,
            _                             => format
        };

        public static void UnbindComputeStage(ID3D11DeviceContext* context)
        {
            var noUAVs = stackalloc ID3D11UnorderedAccessView*[8];
            var noSRVs = stackalloc ID3D11ShaderResourceView*[16];
            var noCBs = stackalloc ID3D11Buffer*[4];
            var noSamplers = stackalloc ID3D11SamplerState*[2];
            new Span<nint>(noUAVs, 8).Clear();
            new Span<nint>(noSRVs, 16).Clear();
            new Span<nint>(noCBs, 4).Clear();
            new Span<nint>(noSamplers, 2).Clear();
            context->CSSetUnorderedAccessViews(0U, 8U, noUAVs, null);
            context->CSSetShaderResources(0U, 16U, noSRVs);
            context->CSSetConstantBuffers(0U, 4U, noCBs);
            context->CSSetSamplers(0U, 2U, noSamplers);
            context->CSSetShader(null, null, 0U);
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RCASConstants
        {
            public uint Config0;
            public uint Config1;
            public uint Config2;
            public uint Config3;
        }

        public static RCASConstants BuildRCASConstants(float sharpness)
        {
            var sharpStops = MathF.Pow(2.0f, -(-2.0f * Math.Clamp(sharpness, 0f, 1f) + 2.0f));
            return new()
            {
                Config0 = BitConverter.SingleToUInt32Bits(sharpStops),
                Config1 = BitConverter.HalfToUInt16Bits((Half)sharpStops) * 0x10001U
            };
        }

        public struct SavedOutputMerger
        {
            private const int MAX_RTVS = 8;

            private fixed ulong rtvs[MAX_RTVS];
            private nint        dsv;

            // FFXIV 提交 Dlss::Evaluate 时 Color/Depth 可能仍挂在 OM 阶段；先保存并解绑，避免 D3D11 因 RTV/DSV 与 CS SRV 冲突将采样槽强制置空致画面全黑。
            public void SaveAndUnbind(ID3D11DeviceContext* context)
            {
                fixed (ulong* rtvPtr = rtvs)
                {
                    ID3D11DepthStencilView* depthView = null;
                    context->OMGetRenderTargets(MAX_RTVS, (ID3D11RenderTargetView**)rtvPtr, &depthView);
                    dsv = (nint)depthView;
                }

                context->OMSetRenderTargets(0U, null, null);
            }

            public void Restore(ID3D11DeviceContext* context)
            {
                fixed (ulong* rtvPtr = rtvs)
                {
                    context->OMSetRenderTargets(MAX_RTVS, (ID3D11RenderTargetView**)rtvPtr, (ID3D11DepthStencilView*)dsv);
                    for (var index = 0; index < MAX_RTVS; index++)
                    {
                        if (rtvPtr[index] != 0UL)
                        {
                            ((ID3D11RenderTargetView*)rtvPtr[index])->Release();
                            rtvPtr[index] = 0UL;
                        }
                    }
                }

                if (dsv != nint.Zero)
                {
                    ((ID3D11DepthStencilView*)dsv)->Release();
                    dsv = nint.Zero;
                }
            }
        }
    }

    internal unsafe struct TemporalDispatchInput
    {
        public ID3D11Texture2D* Color;
        public ID3D11Texture2D* Depth;
        public ID3D11Texture2D* MotionVectors;
        public ID3D11Texture2D* Output;
        public ID3D11Texture2D* Reactive;
        public uint             RenderWidth;
        public uint             RenderHeight;
        public float            JitterX;
        public float            JitterY;
        public float            MotionVectorScaleX;
        public float            MotionVectorScaleY;
        public float            PreExposure;
        public float            FrameTimeMS;
        public float            CameraNear;
        public float            CameraFar;
        public float            CameraFovY;
        public bool             InfiniteFar;
        public bool             Reset;
        public bool             Sharpen;
        public float            Sharpness;
    }

    internal unsafe interface ITemporalUpscaler : IDisposable
    {
        uint MaxRenderWidth { get; }
        uint MaxRenderHeight { get; }
        uint UpscaleWidth { get; }
        uint UpscaleHeight { get; }

        void Dispatch(ID3D11DeviceContext* context, in TemporalDispatchInput input);
    }

    private sealed unsafe class FSR3Upscaler : ITemporalUpscaler
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FSRConstants
        {
            public int   RenderWidth;
            public int   RenderHeight;
            public int   PreviousRenderWidth;
            public int   PreviousRenderHeight;
            public int   UpscaleWidth;
            public int   UpscaleHeight;
            public int   PreviousUpscaleWidth;
            public int   PreviousUpscaleHeight;
            public int   MaxRenderWidth;
            public int   MaxRenderHeight;
            public int   MaxUpscaleWidth;
            public int   MaxUpscaleHeight;
            public float DeviceToViewDepth0;
            public float DeviceToViewDepth1;
            public float DeviceToViewDepth2;
            public float DeviceToViewDepth3;
            public float JitterX;
            public float JitterY;
            public float PreviousJitterX;
            public float PreviousJitterY;
            public float MotionVectorScaleX;
            public float MotionVectorScaleY;
            public float DownscaleFactorX;
            public float DownscaleFactorY;
            public float MotionVectorJitterCancellationX;
            public float MotionVectorJitterCancellationY;
            public float TanHalfFov;
            public float JitterPhaseCount;
            public float DeltaTime;
            public float DeltaPreExposure;
            public float ViewSpaceToMetersFactor;
            public float FrameIndex;
            public float VelocityFactor;
            public float ReactivenessScale;
            public float ShadingChangeScale;
            public float AccumulationAddedPerFrame;
            public float MinDisocclusionAccumulation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SPDConstants
        {
            public uint Mips;
            public uint NumWorkGroups;
            public uint WorkGroupOffsetX;
            public uint WorkGroupOffsetY;
            public uint RenderWidth;
            public uint RenderHeight;
        }

        private readonly struct OwnedViews
        (
            ID3D11ShaderResourceView*  srv,
            ID3D11UnorderedAccessView* uav
        )
        {
            public ID3D11ShaderResourceView*  SRV { get; } = srv;
            public ID3D11UnorderedAccessView* UAV { get; } = uav;
        }

        private sealed class CompiledPass
        (
            ID3D11ComputeShader*              shader,
            FSRShaderBundle.ResourceBinding[] bindings
        )
        {
            public ID3D11ComputeShader*              Shader   { get; } = shader;
            public FSRShaderBundle.ResourceBinding[] Bindings { get; } = bindings;
        }

        private delegate ID3D11ShaderResourceView*  SRVResolver(string name);
        private delegate ID3D11UnorderedAccessView* UAVResolver(string name);

        private const int   MAX_QUEUED_FRAMES = 16;
        private const int   SPD_UAV_MIPS      = 6;
        private const float FLT_EPSILON       = 1.1920929e-7f;

        private static readonly string[] PassNames =
        [
            "prepare_inputs",
            "luma_pyramid",
            "shading_change_pyramid",
            "shading_change",
            "prepare_reactivity",
            "luma_instability",
            "accumulate",
            "accumulate_sharpen",
            "rcas"
        ];

        private readonly ID3D11Device*                      device;
        private readonly List<nint>                         ownedObjects = [];
        private readonly Dictionary<string, CompiledPass>   passes       = new(StringComparer.Ordinal);
        private readonly Dictionary<nint, nint>             inputSRVs    = [];
        private readonly Dictionary<nint, nint>             inputUAVs    = [];
        private readonly OwnedViews[]                       accumulation = new OwnedViews[2];
        private readonly OwnedViews[]                       luma         = new OwnedViews[2];
        private readonly OwnedViews[]                       upscaled     = new OwnedViews[2];
        private readonly OwnedViews[]                       lumaHistory  = new OwnedViews[2];
        private readonly ID3D11UnorderedAccessView*[]       spdMipUAVs   = new ID3D11UnorderedAccessView*[SPD_UAV_MIPS];
        private readonly ID3D11SamplerState*[]              samplers     = new ID3D11SamplerState*[2];

        private readonly OwnedViews    intermediate;
        private readonly OwnedViews    shadingChange;
        private readonly OwnedViews    newLocks;
        private readonly OwnedViews    spdMips;
        private readonly OwnedViews    farthestDepthMip1;
        private readonly OwnedViews    spdAtomic;
        private readonly OwnedViews    dilatedReactiveMasks;
        private readonly OwnedViews    lanczosLUT;
        private readonly OwnedViews    defaultReactivity;
        private readonly OwnedViews    defaultExposure;
        private readonly OwnedViews    frameInfo;
        private readonly OwnedViews    dilatedDepth;
        private readonly OwnedViews    dilatedMotionVectors;
        private readonly OwnedViews    reconstructedPreviousDepth;
        private readonly ID3D11Buffer* constantBuffer;
        private readonly ID3D11Buffer* spdBuffer;
        private readonly ID3D11Buffer* rcasBuffer;

        private FSRConstants constants;
        private bool         firstExecution = true;
        private uint         resourceFrameIndex;
        private float        preExposure;

        public uint MaxRenderWidth { get; }

        public uint MaxRenderHeight { get; }

        public uint UpscaleWidth { get; }

        public uint UpscaleHeight { get; }

        public FSR3Upscaler
        (
            ID3D11Device* device,
            uint          maxRenderWidth,
            uint          maxRenderHeight,
            uint          upscaleWidth,
            uint          upscaleHeight
        )
        {
            VerifyTypedUAVSupport(device);
            this.device     = device;
            MaxRenderWidth  = maxRenderWidth;
            MaxRenderHeight = maxRenderHeight;
            UpscaleWidth    = upscaleWidth;
            UpscaleHeight   = upscaleHeight;

            try
            {
                var bundle = FSRShaderBundle.Load();
                foreach (var passName in PassNames)
                {
                    var entry = bundle[passName];
                    var cs = Own(FSRD3D11.CreateComputeShader(device, entry.Bytecode, passName));
                    passes[passName] = new(cs, entry.Bindings);
                }

                var rw = maxRenderWidth;
                var rh = maxRenderHeight;
                var uw = upscaleWidth;
                var uh = upscaleHeight;
                for (var index = 0; index < 2; index++)
                {
                    accumulation[index] = CreateRWTexture(rw, rh, DXGI_FORMAT_R8_UNORM);
                    luma[index]         = CreateRWTexture(rw, rh, DXGI_FORMAT_R16_FLOAT);
                    upscaled[index]     = CreateRWTexture(uw, uh, DXGI_FORMAT_R16G16B16A16_FLOAT);
                    lumaHistory[index]  = CreateRWTexture(rw, rh, DXGI_FORMAT_R16G16B16A16_FLOAT);
                }

                intermediate               = CreateRWTexture(rw, rh, DXGI_FORMAT_R16_FLOAT);
                shadingChange              = CreateRWTexture(rw / 2U, rh / 2U, DXGI_FORMAT_R8_UNORM);
                newLocks                   = CreateRWTexture(uw, uh, DXGI_FORMAT_R8_UNORM);
                farthestDepthMip1          = CreateRWTexture(rw / 2U, rh / 2U, DXGI_FORMAT_R16_FLOAT);
                spdAtomic                  = CreateRWTexture(1U, 1U, DXGI_FORMAT_R32_UINT);
                dilatedReactiveMasks       = CreateRWTexture(rw, rh, DXGI_FORMAT_R8G8B8A8_UNORM);
                frameInfo                  = CreateRWTexture(1U, 1U, DXGI_FORMAT_R32G32B32A32_FLOAT);
                dilatedDepth               = CreateRWTexture(rw, rh, DXGI_FORMAT_R32_FLOAT);
                dilatedMotionVectors       = CreateRWTexture(rw, rh, DXGI_FORMAT_R16G16_FLOAT);
                reconstructedPreviousDepth = CreateRWTexture(rw, rh, DXGI_FORMAT_R32_UINT);

                var spdW = Math.Max(1U, rw / 2U);
                var spdH = Math.Max(1U, rh / 2U);
                var spdMipCount = (uint)Math.Floor(Math.Log2(Math.Max(spdW, spdH))) + 1U;
                var spdTex = Own(FSRD3D11.CreateTexture(device, spdW, spdH, DXGI_FORMAT_R16G16_FLOAT, spdMipCount, FSRD3D11.BIND_SRV_AND_UAV));
                spdMips = new(Own(FSRD3D11.CreateSRV(device, spdTex)), null);
                for (var mip = 0U; mip < SPD_UAV_MIPS; mip++)
                {
                    spdMipUAVs[mip] = Own(FSRD3D11.CreateUAV(device, spdTex, DXGI_FORMAT_R16G16_FLOAT, Math.Min(mip, spdMipCount - 1U)));
                }

                var lut = stackalloc short[128];
                for (var index = 0; index < 128; index++)
                {
                    lut[index] = (short)Math.Round(Lanczos2(2.0f * index / 127.0f) * 32767.0f);
                }

                lanczosLUT = CreateImmutable1DAs2D(128U, DXGI_FORMAT_R16_SNORM, lut, 256U);

                byte zeroReactivity = 0;
                defaultReactivity = CreateImmutable1DAs2D(1U, DXGI_FORMAT_R8_UNORM, &zeroReactivity, 1U);

                var exposure = stackalloc float[2];
                exposure[0]     = 0f;
                exposure[1]     = 0f;
                defaultExposure = CreateImmutable1DAs2D(1U, DXGI_FORMAT_R32G32_FLOAT, exposure, 8U);

                constantBuffer = Own(FSRD3D11.CreateDynamicConstantBuffer(device, (uint)sizeof(FSRConstants)));
                spdBuffer      = Own(FSRD3D11.CreateDynamicConstantBuffer(device, (uint)sizeof(SPDConstants)));
                rcasBuffer     = Own(FSRD3D11.CreateDynamicConstantBuffer(device, (uint)sizeof(FSRD3D11.RCASConstants)));
                samplers[0]    = Own(FSRD3D11.CreateClampedSampler(device, linear: false));
                samplers[1]    = Own(FSRD3D11.CreateClampedSampler(device, linear: true));
            }
            catch
            {
                Dispose();
                throw;
            }

            constants.MaxUpscaleWidth             = (int)upscaleWidth;
            constants.MaxUpscaleHeight            = (int)upscaleHeight;
            constants.VelocityFactor              = 1.0f;
            constants.ReactivenessScale           = 1.0f;
            constants.ShadingChangeScale          = 1.0f;
            constants.AccumulationAddedPerFrame   = 1.0f / 3.0f;
            constants.MinDisocclusionAccumulation = -1.0f / 3.0f;
        }

        private static void VerifyTypedUAVSupport(ID3D11Device* device)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10))
            {
                throw new NotSupportedException("FSR 3.1 typed UAV loads require Windows 10 or newer.");
            }

            D3D11_FEATURE_DATA_D3D11_OPTIONS2 options = default;
            var supported = device->CheckFeatureSupport(
                                D3D11_FEATURE_D3D11_OPTIONS2,
                                &options,
                                (uint)sizeof(D3D11_FEATURE_DATA_D3D11_OPTIONS2)) >= 0 &&
                            options.TypedUAVLoadAdditionalFormats;

            ReadOnlySpan<DXGI_FORMAT> formats = [DXGI_FORMAT_R32G32B32A32_FLOAT, DXGI_FORMAT_R16G16_FLOAT];
            foreach (var format in formats)
            {
                var fmtSupport = new D3D11_FEATURE_DATA_FORMAT_SUPPORT2 { InFormat = format };
                supported &= device->CheckFeatureSupport(
                                 D3D11_FEATURE_FORMAT_SUPPORT2,
                                 &fmtSupport,
                                 (uint)sizeof(D3D11_FEATURE_DATA_FORMAT_SUPPORT2)) >= 0 &&
                             (fmtSupport.OutFormatSupport2 & (uint)D3D11_FORMAT_SUPPORT2_UAV_TYPED_LOAD) != 0U;
            }

            if (!supported)
            {
                throw new NotSupportedException("Current D3D11 device does not support typed UAV loads required by FSR 3.1.");
            }
        }

        public void Dispatch
        (
            ID3D11DeviceContext*     context,
            in TemporalDispatchInput input
        )
        {
            var colorSRV = GetOrCreateInputSRV(input.Color);
            var depthSRV = GetOrCreateInputSRV(input.Depth);
            var mvSRV = GetOrCreateInputSRV(input.MotionVectors);
            var outputUAV = GetOrCreateInputUAV(input.Output);
            var reactiveSRV = input.Reactive != null ? GetOrCreateInputSRV(input.Reactive) : defaultReactivity.SRV;

            if (firstExecution)
            {
                ClearFloat(context, accumulation[0].UAV, 0f);
                ClearFloat(context, accumulation[1].UAV, 0f);
                ClearFloat(context, luma[0].UAV, 0f);
                ClearFloat(context, luma[1].UAV, 0f);
            }

            var odd = (resourceFrameIndex & 1U) != 0U;
            var srvIdx = odd ? 1 : 0;
            var uavIdx = odd ? 0 : 1;
            var reset = input.Reset || firstExecution;
            firstExecution = false;

            UpdateConstants(in input, reset);

            if (reset)
            {
                ClearFloat(context, accumulation[srvIdx].UAV, 0f);
                ClearFloat(context, frameInfo.UAV, -1f, 1f);
            }

            ClearUInt(context, reconstructedPreviousDepth.UAV, 0U);
            ClearUInt(context, spdAtomic.UAV, 0U);
            foreach (var mipUAV in spdMipUAVs)
            {
                ClearFloat(context, mipUAV, 0f);
            }

            SetupSPD(input.RenderWidth, input.RenderHeight, out var spdGroupsX, out var spdGroupsY, out var spdConsts);
            var rcasConsts = FSRD3D11.BuildRCASConstants(input.Sharpness);

            FSRD3D11.UploadConstantBuffer(context, constantBuffer, in constants);
            FSRD3D11.UploadConstantBuffer(context, spdBuffer, in spdConsts);
            FSRD3D11.UploadConstantBuffer(context, rcasBuffer, in rcasConsts);

            var curLuma = odd ? 1 : 0;
            var prevLuma = odd ? 0 : 1;

            ID3D11ShaderResourceView* ResolveSRV(string name) => name switch
            {
                "r_input_color_jittered"                => colorSRV,
                "r_input_motion_vectors"                => mvSRV,
                "r_input_depth"                         => depthSRV,
                "r_input_exposure"                      => defaultExposure.SRV,
                "r_reactive_mask"                       => reactiveSRV,
                "r_transparency_and_composition_mask"   => defaultReactivity.SRV,
                "r_reconstructed_previous_nearest_depth" => reconstructedPreviousDepth.SRV,
                "r_dilated_motion_vectors"              => dilatedMotionVectors.SRV,
                "r_dilated_depth"                       => dilatedDepth.SRV,
                "r_internal_upscaled_color"             => upscaled[srvIdx].SRV,
                "r_accumulation"                        => accumulation[srvIdx].SRV,
                "r_luma_history"                        => lumaHistory[srvIdx].SRV,
                "r_rcas_input"                          => upscaled[uavIdx].SRV,
                "r_lanczos_lut"                         => lanczosLUT.SRV,
                "r_spd_mips"                            => spdMips.SRV,
                "r_dilated_reactive_masks"              => dilatedReactiveMasks.SRV,
                "r_new_locks"                           => newLocks.SRV,
                "r_farthest_depth" or "r_luma_instability" => intermediate.SRV,
                "r_farthest_depth_mip1"                 => farthestDepthMip1.SRV,
                "r_shading_change"                      => shadingChange.SRV,
                "r_current_luma"                        => luma[curLuma].SRV,
                "r_previous_luma"                       => luma[prevLuma].SRV,
                "r_frame_info"                          => frameInfo.SRV,
                _                                       => throw new InvalidOperationException($"Unknown FSR SRV '{name}'.")
            };

            ID3D11UnorderedAccessView* ResolveUAV(string name) => name switch
            {
                "rw_reconstructed_previous_nearest_depth" => reconstructedPreviousDepth.UAV,
                "rw_dilated_motion_vectors"               => dilatedMotionVectors.UAV,
                "rw_dilated_depth"                        => dilatedDepth.UAV,
                "rw_internal_upscaled_color"              => upscaled[uavIdx].UAV,
                "rw_accumulation"                         => accumulation[uavIdx].UAV,
                "rw_luma_history"                         => lumaHistory[uavIdx].UAV,
                "rw_upscaled_output"                      => outputUAV,
                "rw_dilated_reactive_masks"               => dilatedReactiveMasks.UAV,
                "rw_frame_info"                           => frameInfo.UAV,
                "rw_spd_global_atomic"                    => spdAtomic.UAV,
                "rw_new_locks"                            => newLocks.UAV,
                "rw_shading_change"                       => shadingChange.UAV,
                "rw_farthest_depth" or "rw_luma_instability" => intermediate.UAV,
                "rw_farthest_depth_mip1"                  => farthestDepthMip1.UAV,
                "rw_current_luma"                         => luma[curLuma].UAV,
                _ when name.StartsWith("rw_spd_mip", StringComparison.Ordinal) => spdMipUAVs[name[^1] - '0'],
                _                                         => throw new InvalidOperationException($"Unknown FSR UAV '{name}'.")
            };

            var srcX = (uint)(constants.RenderWidth + 7) / 8U;
            var srcY = (uint)(constants.RenderHeight + 7) / 8U;
            var dstX = (uint)(constants.UpscaleWidth + 7) / 8U;
            var dstY = (uint)(constants.UpscaleHeight + 7) / 8U;
            var chgX = (uint)((int)(constants.RenderWidth * 0.5f) + 7) / 8U;
            var chgY = (uint)((int)(constants.RenderHeight * 0.5f) + 7) / 8U;

            var savedOM = default(FSRD3D11.SavedOutputMerger);
            savedOM.SaveAndUnbind(context);
            try
            {
                RunPass(context, "prepare_inputs", srcX, srcY, ResolveSRV, ResolveUAV);
                RunPass(context, "luma_pyramid", spdGroupsX, spdGroupsY, ResolveSRV, ResolveUAV);
                RunPass(context, "shading_change_pyramid", spdGroupsX, spdGroupsY, ResolveSRV, ResolveUAV);
                RunPass(context, "shading_change", chgX, chgY, ResolveSRV, ResolveUAV);
                RunPass(context, "prepare_reactivity", srcX, srcY, ResolveSRV, ResolveUAV);
                RunPass(context, "luma_instability", srcX, srcY, ResolveSRV, ResolveUAV);
                RunPass(context, input.Sharpen ? "accumulate_sharpen" : "accumulate", dstX, dstY, ResolveSRV, ResolveUAV);
                if (input.Sharpen)
                {
                    RunPass(context, "rcas", (uint)(constants.UpscaleWidth + 15) / 16U, (uint)(constants.UpscaleHeight + 15) / 16U, ResolveSRV, ResolveUAV);
                }

                FSRD3D11.UnbindComputeStage(context);
            }
            finally
            {
                savedOM.Restore(context);
            }

            resourceFrameIndex = (resourceFrameIndex + 1U) % MAX_QUEUED_FRAMES;
        }

        private void UpdateConstants
        (
            in TemporalDispatchInput input,
            bool                     reset
        )
        {
            ref var c = ref constants;
            c.PreviousJitterX = c.JitterX;
            c.PreviousJitterY = c.JitterY;
            c.JitterX         = input.JitterX;
            c.JitterY         = input.JitterY;

            c.PreviousRenderWidth  = c.RenderWidth;
            c.PreviousRenderHeight = c.RenderHeight;
            c.RenderWidth          = (int)input.RenderWidth;
            c.RenderHeight         = (int)input.RenderHeight;
            c.MaxRenderWidth       = (int)MaxRenderWidth;
            c.MaxRenderHeight      = (int)MaxRenderHeight;

            var aspect = input.RenderWidth / (float)Math.Max(1U, input.RenderHeight);
            var safeFovY = Math.Clamp(input.CameraFovY, 0.05f, 3.0f);
            var horizontalFov = MathF.Atan(MathF.Tan(safeFovY * 0.5f) * aspect) * 2.0f;
            c.TanHalfFov              = MathF.Tan(horizontalFov * 0.5f);
            c.ViewSpaceToMetersFactor = 1.0f;

            // FFXIV 深度缓冲为 Reversed-Z（近平面 = 1，远平面 = 0）。
            var near = MathF.Max(input.CameraNear, input.CameraFar);
            var far = MathF.Min(input.CameraNear, input.CameraFar);
            var denom = near - far;
            var q = MathF.Abs(denom) > 1e-6f ? far / denom : 0f;
            c.DeviceToViewDepth0 = -1.0f * (input.InfiniteFar ? FLT_EPSILON : q);
            c.DeviceToViewDepth1 = input.InfiniteFar ? far : q * near;
            var cotHalfFovY = MathF.Cos(0.5f * safeFovY) / MathF.Sin(0.5f * safeFovY);
            c.DeviceToViewDepth2 = 1.0f / (cotHalfFovY / aspect);
            c.DeviceToViewDepth3 = 1.0f / cotHalfFovY;

            c.PreviousUpscaleWidth  = c.UpscaleWidth;
            c.PreviousUpscaleHeight = c.UpscaleHeight;
            c.UpscaleWidth          = (int)UpscaleWidth;
            c.UpscaleHeight         = (int)UpscaleHeight;
            c.DownscaleFactorX      = c.RenderWidth / (float)c.UpscaleWidth;
            c.DownscaleFactorY      = c.RenderHeight / (float)c.UpscaleHeight;

            var prevExposure = preExposure;
            preExposure        = input.PreExposure != 0.0f ? input.PreExposure : 1.0f;
            c.DeltaPreExposure = prevExposure > 0.0f ? preExposure / prevExposure : 1.0f;

            c.MotionVectorScaleX = input.MotionVectorScaleX / Math.Max(1, c.RenderWidth);
            c.MotionVectorScaleY = input.MotionVectorScaleY / Math.Max(1, c.RenderHeight);

            var phaseCount = (int)(8.0f * MathF.Pow(c.UpscaleWidth / (float)Math.Max(1, c.RenderWidth), 2.0f));
            if (reset || c.JitterPhaseCount == 0f)
            {
                c.JitterPhaseCount = phaseCount;
            }
            else if (phaseCount > c.JitterPhaseCount)
            {
                c.JitterPhaseCount++;
            }
            else if (phaseCount < c.JitterPhaseCount)
            {
                c.JitterPhaseCount--;
            }

            c.DeltaTime  = Math.Clamp(input.FrameTimeMS / 1000.0f, 0.0f, 1.0f);
            c.FrameIndex = reset ? 0.0f : c.FrameIndex + 1.0f;
        }

        private void RunPass
        (
            ID3D11DeviceContext* context,
            string               passName,
            uint                 groupsX,
            uint                 groupsY,
            SRVResolver          resolveSRV,
            UAVResolver          resolveUAV
        )
        {
            var pass = passes[passName];
            var srvs = stackalloc ID3D11ShaderResourceView*[16];
            var uavs = stackalloc ID3D11UnorderedAccessView*[16];
            var cbs = stackalloc ID3D11Buffer*[4];
            new Span<nint>(srvs, 16).Clear();
            new Span<nint>(uavs, 16).Clear();
            new Span<nint>(cbs, 4).Clear();

            var uavCount = 0U;
            var cbCount = 0U;
            foreach (var binding in pass.Bindings)
            {
                switch (binding.Kind)
                {
                    case FSRShaderBundle.BindingKind.SRV:
                        srvs[binding.Slot] = resolveSRV(binding.Name);
                        break;
                    case FSRShaderBundle.BindingKind.UAV:
                        uavs[binding.Slot] = resolveUAV(binding.Name);
                        uavCount           = Math.Max(uavCount, (uint)binding.Slot + 1U);
                        break;
                    case FSRShaderBundle.BindingKind.CBuffer:
                        cbs[binding.Slot] = binding.Name switch
                        {
                            "cbSPD"  => spdBuffer,
                            "cbRCAS" => rcasBuffer,
                            _        => constantBuffer
                        };
                        cbCount = Math.Max(cbCount, (uint)binding.Slot + 1U);
                        break;
                }
            }

            var noUAVs = stackalloc ID3D11UnorderedAccessView*[8];
            new Span<nint>(noUAVs, 8).Clear();
            context->CSSetUnorderedAccessViews(0U, 8U, noUAVs, null);
            context->CSSetShaderResources(0U, 16U, srvs);
            context->CSSetUnorderedAccessViews(0U, Math.Clamp(uavCount, 1U, 8U), uavs, null);
            context->CSSetConstantBuffers(0U, cbCount, cbs);
            fixed (ID3D11SamplerState** samplerPtr = samplers)
            {
                context->CSSetSamplers(0U, 2U, samplerPtr);
            }

            context->CSSetShader(pass.Shader, null, 0U);
            context->Dispatch(Math.Max(1U, groupsX), Math.Max(1U, groupsY), 1U);
        }

        private static void ClearFloat
        (
            ID3D11DeviceContext*       context,
            ID3D11UnorderedAccessView* uav,
            float                      x,
            float                      y = 0f
        )
        {
            var values = stackalloc float[4];
            values[0] = x;
            values[1] = y;
            values[2] = 0f;
            values[3] = 0f;
            context->ClearUnorderedAccessViewFloat(uav, values);
        }

        private static void ClearUInt
        (
            ID3D11DeviceContext*       context,
            ID3D11UnorderedAccessView* uav,
            uint                       value
        )
        {
            var values = stackalloc uint[4];
            values[0] = value;
            values[1] = value;
            values[2] = value;
            values[3] = value;
            context->ClearUnorderedAccessViewUint(uav, values);
        }

        private static void SetupSPD
        (
            uint             width,
            uint             height,
            out uint         groupsX,
            out uint         groupsY,
            out SPDConstants spd
        )
        {
            var safeW = Math.Max(1U, width);
            var safeH = Math.Max(1U, height);
            groupsX = (safeW - 1U) / 64U + 1U;
            groupsY = (safeH - 1U) / 64U + 1U;
            spd = new()
            {
                NumWorkGroups = groupsX * groupsY,
                Mips          = (uint)Math.Min(Math.Floor(Math.Log2(Math.Max(safeW, safeH))), 12.0),
                RenderWidth   = safeW,
                RenderHeight  = safeH
            };
        }

        private static float Lanczos2(float x) =>
            MathF.Abs(x) < 1e-6f
                ? 1.0f
                : MathF.Sin(MathF.PI * x) / (MathF.PI * x) * (MathF.Sin(0.5f * MathF.PI * x) / (0.5f * MathF.PI * x));

        private ID3D11ShaderResourceView* GetOrCreateInputSRV(ID3D11Texture2D* texture)
        {
            var key = (nint)texture;
            if (!inputSRVs.TryGetValue(key, out var srvPtr))
            {
                var fmt = FSRD3D11.ReadableDepthOrColorFormat(FSRD3D11.GetDesc(texture).Format);
                srvPtr         = (nint)FSRD3D11.CreateSRV(device, texture, fmt);
                inputSRVs[key] = srvPtr;
            }

            return (ID3D11ShaderResourceView*)srvPtr;
        }

        private ID3D11UnorderedAccessView* GetOrCreateInputUAV(ID3D11Texture2D* texture)
        {
            var key = (nint)texture;
            if (!inputUAVs.TryGetValue(key, out var uavPtr))
            {
                uavPtr         = (nint)FSRD3D11.CreateUAV(device, texture, FSRD3D11.GetDesc(texture).Format);
                inputUAVs[key] = uavPtr;
            }

            return (ID3D11UnorderedAccessView*)uavPtr;
        }

        private OwnedViews CreateRWTexture
        (
            uint        width,
            uint        height,
            DXGI_FORMAT format
        )
        {
            var tex = Own(FSRD3D11.CreateTexture(device, width, height, format, 1U, FSRD3D11.BIND_SRV_AND_UAV));
            return new(Own(FSRD3D11.CreateSRV(device, tex)), Own(FSRD3D11.CreateUAV(device, tex, format)));
        }

        private OwnedViews CreateImmutable1DAs2D
        (
            uint        width,
            DXGI_FORMAT format,
            void*       data,
            uint        pitch
        )
        {
            var tex = Own(FSRD3D11.CreateTexture(device, width, 1U, format, 1U, (uint)D3D11_BIND_SHADER_RESOURCE, data, pitch));
            return new(Own(FSRD3D11.CreateSRV(device, tex)), null);
        }

        private T* Own<T>(T* comObj) where T : unmanaged
        {
            ownedObjects.Add((nint)comObj);
            return comObj;
        }

        public void Dispose()
        {
            foreach (var view in inputSRVs.Values)
            {
                FSRD3D11.Release((IUnknown*)view);
            }

            foreach (var view in inputUAVs.Values)
            {
                FSRD3D11.Release((IUnknown*)view);
            }

            inputSRVs.Clear();
            inputUAVs.Clear();

            for (var index = ownedObjects.Count - 1; index >= 0; index--)
            {
                FSRD3D11.Release((IUnknown*)ownedObjects[index]);
            }

            ownedObjects.Clear();
        }
    }

    private sealed unsafe class FSREffectMask : IDisposable
    {
        private static readonly CompSig WeatherRenderSig = new(
            "40 57 48 83 EC ?? C6 81 ?? ?? ?? ?? ?? 48 8B F9");
        private delegate nint WeatherRenderDelegate(nint renderer);

        private static readonly CompSig WeatherFinishSig = new(
            "E8 ?? ?? ?? ?? 48 8D BB ?? ?? ?? ?? 4C 39 6F");
        private delegate void WeatherFinishDelegate(nint renderer);

        private static readonly CompSig EffectsMaskEnabledSig = new(
            "E8 ?? ?? ?? ?? E8 ?? ?? ?? ?? 4C 8B 35");
        private delegate void EffectsMaskEnabledDelegate(byte enabled);

        private delegate void SetRenderTargetsDelegate
        (
            KernelContext*  context,
            int             count,
            KernelTexture** targets,
            KernelTexture*  depth,
            short           a4,
            short           a5,
            short           a6,
            short           a7
        );

        [StructLayout(LayoutKind.Sequential)]
        private struct MaskConstants
        {
            public float Scale;
            public float Pad0;
            public float Pad1;
            public float Pad2;
        }

        private const TextureFlags MASK_TARGET_FLAGS = TextureFlags.TextureRenderTarget | TextureFlags.ReadWrite | TextureFlags.UserManaged;
        private const uint         ALLOCATION_CLASS  = 3U;

        private readonly Hook<WeatherRenderDelegate>?      weatherRenderHook;
        private readonly Hook<WeatherFinishDelegate>?      weatherFinishHook;
        private readonly Hook<EffectsMaskEnabledDelegate>? effectsMaskEnabledHook;
        private readonly Hook<SetRenderTargetsDelegate>?   setRenderTargetsHook;
        private readonly HashSet<nint>                     forcedWeather = [];

        private volatile bool  active;
        private volatile float responsiveness;
        private volatile nint  customMask;
        private volatile bool  redirectWeather;
        private volatile bool  redirectEffects;
        private volatile bool  stopped;

        private PostEffectFlags savedDepthOfFieldFlag;
        private bool            savedUpdatedDepthOfField;

        private ID3D11Device*              device;
        private ID3D11ComputeShader*       convertShader;
        private ID3D11Buffer*              constantBuffer;
        private ID3D11Texture2D*           reactiveTexture;
        private ID3D11UnorderedAccessView* reactiveUAV;
        private nint                       clearedMask;
        private bool                       reactiveWritten;

        public bool Available { get; }

        public FSREffectMask()
        {
            try
            {
                var setRTAddr = (nint)KernelContext.MemberFunctionPointers.SetRenderTargets;
                if (setRTAddr == nint.Zero)
                {
                    return;
                }

                weatherRenderHook      = WeatherRenderSig.GetHook<WeatherRenderDelegate>(WeatherRenderDetour);
                weatherFinishHook      = WeatherFinishSig.GetHook<WeatherFinishDelegate>(WeatherFinishDetour);
                effectsMaskEnabledHook = EffectsMaskEnabledSig.GetHook<EffectsMaskEnabledDelegate>(EffectsMaskEnabledDetour);
                setRenderTargetsHook   = DalamudServices.Hook.HookFromAddress<SetRenderTargetsDelegate>(setRTAddr, SetRenderTargetsDetour);

                weatherRenderHook.Enable();
                weatherFinishHook.Enable();
                effectsMaskEnabledHook.Enable();
                setRenderTargetsHook.Enable();
                Available = true;
            }
            catch (Exception exception)
            {
                weatherRenderHook?.Dispose();
                weatherFinishHook?.Dispose();
                effectsMaskEnabledHook?.Dispose();
                setRenderTargetsHook?.Dispose();
                DalamudServices.PluginLog.Debug(exception, "[FrameOptimization] FSR EffectMask hooks unavailable; running without VFX reactive mask.");
            }
        }

        public void Configure
        (
            bool  upscalingActive,
            float effectResponsiveness
        )
        {
            responsiveness = effectResponsiveness;
            active         = Available && !stopped && upscalingActive && effectResponsiveness > 0.001f;
        }

        private static KernelTexture* GameEffectMask
        {
            get
            {
                var rtm = RenderTargetManager.Instance();
                return rtm != null ? rtm->DepthOfFieldEffectMask : null;
            }
        }

        private static bool GameUsesDepthOfFieldMask(PostEffectManager* postEffects) =>
            (postEffects->Flags & PostEffectFlags.DepthOfField) != 0 &&
            postEffects->DepthOfField.UseUpdatedDepthOfField;

        private nint WeatherRenderDetour(nint renderer)
        {
            var postEffects = PostEffectManager.Instance();
            if (!active || postEffects == null || !EnsureCustomMask())
            {
                return weatherRenderHook!.Original(renderer);
            }

            if (forcedWeather.Count == 0)
            {
                if (GameUsesDepthOfFieldMask(postEffects))
                {
                    return weatherRenderHook!.Original(renderer);
                }

                savedDepthOfFieldFlag                         = postEffects->Flags & PostEffectFlags.DepthOfField;
                savedUpdatedDepthOfField                      = postEffects->DepthOfField.UseUpdatedDepthOfField;
                postEffects->Flags                           |= PostEffectFlags.DepthOfField;
                postEffects->DepthOfField.UseUpdatedDepthOfField = true;
            }

            forcedWeather.Add(renderer);
            redirectWeather = true;
            var result = weatherRenderHook!.Original(renderer);
            redirectWeather = false;
            return result;
        }

        private void WeatherFinishDetour(nint renderer)
        {
            weatherFinishHook!.Original(renderer);
            if (forcedWeather.Remove(renderer) && forcedWeather.Count == 0)
            {
                RestoreDepthOfFieldFlags();
            }
        }

        private void RestoreDepthOfFieldFlags()
        {
            var postEffects = PostEffectManager.Instance();
            if (postEffects == null)
            {
                return;
            }

            postEffects->Flags = (postEffects->Flags & ~PostEffectFlags.DepthOfField) | savedDepthOfFieldFlag;
            postEffects->DepthOfField.UseUpdatedDepthOfField = savedUpdatedDepthOfField;
        }

        private void EffectsMaskEnabledDetour(byte enabled)
        {
            if (forcedWeather.Count > 0)
            {
                forcedWeather.Clear();
                RestoreDepthOfFieldFlags();
                enabled = savedDepthOfFieldFlag != 0 && savedUpdatedDepthOfField ? (byte)1 : (byte)0;
            }

            redirectEffects = active && enabled == 0 && EnsureCustomMask();
            effectsMaskEnabledHook!.Original(redirectEffects ? (byte)1 : enabled);
        }

        private void SetRenderTargetsDetour
        (
            KernelContext*  context,
            int             count,
            KernelTexture** targets,
            KernelTexture*  depth,
            short           a4,
            short           a5,
            short           a6,
            short           a7
        )
        {
            var ours = customMask;
            if (ours == nint.Zero || count != 2 || !(redirectWeather || redirectEffects) || targets == null || targets[1] != GameEffectMask)
            {
                setRenderTargetsHook!.Original(context, count, targets, depth, a4, a5, a6, a7);
                return;
            }

            var redirected = stackalloc KernelTexture*[2];
            redirected[0] = targets[0];
            redirected[1] = (KernelTexture*)ours;
            setRenderTargetsHook!.Original(context, count, redirected, depth, a4, a5, a6, a7);
        }

        private bool EnsureCustomMask()
        {
            var gameMask = GameEffectMask;
            if (gameMask == null || gameMask->AllocatedWidth == 0U || gameMask->AllocatedHeight == 0U)
            {
                return false;
            }

            var current = (KernelTexture*)customMask;
            if (current != null &&
                current->AllocatedWidth == gameMask->AllocatedWidth &&
                current->AllocatedHeight == gameMask->AllocatedHeight)
            {
                return true;
            }

            if (current != null)
            {
                current->DecRef();
            }

            current = KernelTexture.CreateTexture2D(
                (int)gameMask->AllocatedWidth,
                (int)gameMask->AllocatedHeight,
                1,
                TextureFormat.B8G8R8A8_UNORM,
                MASK_TARGET_FLAGS,
                ALLOCATION_CLASS);
            customMask = (nint)current;
            return current != null;
        }

        public ID3D11Texture2D* Resolve
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     colorTexture
        )
        {
            if (!Available || stopped || colorTexture == null)
            {
                return null;
            }

            var desc = FSRD3D11.GetDesc(colorTexture);
            EnsureReactiveTarget(context, desc.Width, desc.Height);

            var mask = (KernelTexture*)customMask;
            var zero = stackalloc float[4];
            zero[0] = 0f;
            zero[1] = 0f;
            zero[2] = 0f;
            zero[3] = 0f;

            var written = false;
            if (mask != null && mask->MipRenderTargets != null)
            {
                if ((nint)mask == clearedMask && active && mask->D3D11ShaderResourceView != null)
                {
                    DispatchConvert(context, mask, desc.Width, desc.Height);
                    written = true;
                }

                var rtv = (ID3D11RenderTargetView*)mask->GetMipRenderTarget(0)->D3D11RenderTargetViewOrDepthStencilView;
                if (rtv != null)
                {
                    context->ClearRenderTargetView(rtv, zero);
                    clearedMask = (nint)mask;
                }
            }

            if (!written && reactiveWritten && reactiveUAV != null)
            {
                context->ClearUnorderedAccessViewFloat(reactiveUAV, zero);
            }

            reactiveWritten = written;
            return reactiveTexture;
        }

        private void DispatchConvert
        (
            ID3D11DeviceContext* context,
            KernelTexture*       mask,
            uint                 width,
            uint                 height
        )
        {
            var cbData = new MaskConstants { Scale = responsiveness };
            FSRD3D11.UploadConstantBuffer(context, constantBuffer, in cbData);

            var srv = (ID3D11ShaderResourceView*)mask->D3D11ShaderResourceView;
            var uav = reactiveUAV;
            var cb = constantBuffer;
            ID3D11ShaderResourceView* nullSRV = null;
            ID3D11UnorderedAccessView* nullUAV = null;

            context->CSSetShaderResources(0U, 1U, &srv);
            context->CSSetUnorderedAccessViews(0U, 1U, &uav, null);
            context->CSSetConstantBuffers(0U, 1U, &cb);
            context->CSSetShader(convertShader, null, 0U);
            context->Dispatch((width + 7U) / 8U, (height + 7U) / 8U, 1U);

            context->CSSetUnorderedAccessViews(0U, 1U, &nullUAV, null);
            context->CSSetShaderResources(0U, 1U, &nullSRV);
            context->CSSetShader(null, null, 0U);
        }

        private void EnsureReactiveTarget
        (
            ID3D11DeviceContext* context,
            uint                 width,
            uint                 height
        )
        {
            if (device == null)
            {
                ID3D11Device* dev = null;
                context->GetDevice(&dev);
                device = dev;
                var entry = FSRShaderBundle.Load()["effect_reactive"];
                convertShader  = FSRD3D11.CreateComputeShader(dev, entry.Bytecode, "effect_reactive");
                constantBuffer = FSRD3D11.CreateDynamicConstantBuffer(dev, (uint)sizeof(MaskConstants));
            }

            if (reactiveTexture != null)
            {
                var curDesc = FSRD3D11.GetDesc(reactiveTexture);
                if (curDesc.Width == width && curDesc.Height == height)
                {
                    return;
                }

                FSRD3D11.Release(reactiveUAV);
                FSRD3D11.Release(reactiveTexture);
                reactiveUAV     = null;
                reactiveTexture = null;
            }

            // 优先使用 NT 共享句柄创建反应遮罩，使 DX12 桥接管线可直接零拷贝打开；驱动不支持时回退普通 D3D11 纹理。
            try
            {
                reactiveTexture = FSRD3D11.CreateTexture(
                    device,
                    width,
                    height,
                    DXGI_FORMAT_R8_UNORM,
                    1U,
                    FSRD3D11.BIND_SRV_AND_UAV,
                    miscFlags: D3D12InteropBridge.MISC_SHARED_NT_HANDLE);
            }
            catch
            {
                reactiveTexture = FSRD3D11.CreateTexture(device, width, height, DXGI_FORMAT_R8_UNORM, 1U, FSRD3D11.BIND_SRV_AND_UAV);
            }

            reactiveUAV     = FSRD3D11.CreateUAV(device, reactiveTexture, DXGI_FORMAT_R8_UNORM);
            reactiveWritten = true;
        }

        public void Stop()
        {
            stopped = true;
            active  = false;
        }

        public void Dispose()
        {
            stopped = true;
            active  = false;

            weatherRenderHook?.Disable();
            weatherFinishHook?.Disable();
            effectsMaskEnabledHook?.Disable();
            setRenderTargetsHook?.Disable();

            weatherRenderHook?.Dispose();
            weatherFinishHook?.Dispose();
            effectsMaskEnabledHook?.Dispose();
            setRenderTargetsHook?.Dispose();

            if (forcedWeather.Count > 0)
            {
                forcedWeather.Clear();
                RestoreDepthOfFieldFlags();
            }

            var current = (KernelTexture*)customMask;
            customMask = nint.Zero;
            if (current != null)
            {
                current->DecRef();
            }

            FSRD3D11.Release(reactiveUAV);
            FSRD3D11.Release(reactiveTexture);
            FSRD3D11.Release(constantBuffer);
            FSRD3D11.Release(convertShader);
            FSRD3D11.Release(device);
            reactiveUAV     = null;
            reactiveTexture = null;
            constantBuffer  = null;
            convertShader   = null;
            device          = null;
        }
    }
}
