using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D_FEATURE_LEVEL;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.D3D11_RESOURCE_MISC_FLAG;
using static TerraFX.Interop.DirectX.D3D12_COMMAND_LIST_TYPE;
using static TerraFX.Interop.DirectX.D3D12_FENCE_FLAGS;
using static TerraFX.Interop.DirectX.D3D12_HEAP_FLAGS;
using static TerraFX.Interop.DirectX.D3D12_HEAP_TYPE;
using static TerraFX.Interop.DirectX.D3D12_RESOURCE_FLAGS;
using static TerraFX.Interop.DirectX.D3D12_RESOURCE_STATES;
using static TerraFX.Interop.DirectX.DXGI;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal static class PEBinaryValidator
    {
        public static bool Validate64BitDLL
        (
            ReadOnlySpan<byte>   peBytes,
            ReadOnlySpan<string> requiredExports,
            out string           error
        )
        {
            error = string.Empty;
            if (peBytes.Length < 0x100 || peBytes[0] != (byte)'M' || peBytes[1] != (byte)'Z')
            {
                error = "Not a valid PE binary.";
                return false;
            }

            var peOffset = BitConverter.ToInt32(peBytes.Slice(0x3C, 4));
            if (peOffset < 0 || peOffset + 24 + 120 > peBytes.Length ||
                peBytes[peOffset] != (byte)'P' || peBytes[peOffset + 1] != (byte)'E' ||
                peBytes[peOffset + 2] != 0 || peBytes[peOffset + 3] != 0)
            {
                error = "Invalid PE header.";
                return false;
            }

            var machine = BitConverter.ToUInt16(peBytes.Slice(peOffset + 4, 2));
            var numSections = BitConverter.ToUInt16(peBytes.Slice(peOffset + 6, 2));
            var optSize = BitConverter.ToUInt16(peBytes.Slice(peOffset + 20, 2));
            var optOffset = peOffset + 24;
            var optMagic = BitConverter.ToUInt16(peBytes.Slice(optOffset, 2));
            if (machine != 0x8664 || optMagic != 0x20B || optSize < 120)
            {
                error = "Expected 64-bit Windows DLL.";
                return false;
            }

            var sectionOffset = optOffset + optSize;
            if (numSections == 0 || sectionOffset + numSections * 40 > peBytes.Length)
            {
                error = "Invalid PE section table.";
                return false;
            }

            if (requiredExports.Length == 0)
            {
                return true;
            }

            var exportRVA = BitConverter.ToUInt32(peBytes.Slice(optOffset + 112, 4));
            if (exportRVA == 0U)
            {
                error = "Missing PE export directory.";
                return false;
            }

            var exportOffset = RVAToFileOffset(peBytes, sectionOffset, numSections, exportRVA);
            if (exportOffset < 0 || exportOffset + 40 > peBytes.Length)
            {
                error = "Invalid PE export directory.";
                return false;
            }

            var nameCount = BitConverter.ToUInt32(peBytes.Slice(exportOffset + 24, 4));
            var namesRVA = BitConverter.ToUInt32(peBytes.Slice(exportOffset + 32, 4));
            var namesOffset = RVAToFileOffset(peBytes, sectionOffset, numSections, namesRVA);
            if (namesOffset < 0 || nameCount == 0U || nameCount > 16384U || namesOffset + nameCount * 4L > peBytes.Length)
            {
                error = "Invalid PE export name table.";
                return false;
            }

            var found = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0U; index < nameCount; index++)
            {
                var nameRVA = BitConverter.ToUInt32(peBytes.Slice(namesOffset + (int)(index * 4U), 4));
                var nameOffset = RVAToFileOffset(peBytes, sectionOffset, numSections, nameRVA);
                if (nameOffset < 0)
                {
                    continue;
                }

                var end = nameOffset;
                while (end < peBytes.Length && peBytes[end] != 0 && end - nameOffset < 160)
                {
                    end++;
                }

                found.Add(Encoding.ASCII.GetString(peBytes.Slice(nameOffset, end - nameOffset)));
            }

            foreach (var required in requiredExports)
            {
                if (!found.Contains(required))
                {
                    error = $"Missing export '{required}'.";
                    return false;
                }
            }

            return true;
        }

        private static int RVAToFileOffset
        (
            ReadOnlySpan<byte> peBytes,
            int                sectionOffset,
            int                sectionCount,
            uint               rva
        )
        {
            for (var index = 0; index < sectionCount; index++)
            {
                var off = sectionOffset + index * 40;
                var virtualSize = BitConverter.ToUInt32(peBytes.Slice(off + 8, 4));
                var virtualAddress = BitConverter.ToUInt32(peBytes.Slice(off + 12, 4));
                var rawSize = BitConverter.ToUInt32(peBytes.Slice(off + 16, 4));
                var rawPtr = BitConverter.ToUInt32(peBytes.Slice(off + 20, 4));
                var span = Math.Max(virtualSize, rawSize);
                if (rva >= virtualAddress && rva < virtualAddress + span)
                {
                    var fileOff = (long)(rva - virtualAddress) + rawPtr;
                    return fileOff >= 0 && fileOff < peBytes.Length ? (int)fileOff : -1;
                }
            }

            return -1;
        }

        public static string ReadFileVersion(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return string.Empty;
            }

            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                return info.FileMajorPart > 0 || info.FileMinorPart > 0 || info.FileBuildPart > 0
                    ? $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}"
                    : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static readonly string GameDirectory = ResolveGameDirectory();

        public static string TryGetGameDirectory() => GameDirectory;

        private static string ResolveGameDirectory()
        {
            var exePath = Environment.ProcessPath;
            return !string.IsNullOrEmpty(exePath) ? Path.GetDirectoryName(exePath) ?? string.Empty : string.Empty;
        }

        public static bool Validate64BitDLLFile
        (
            string               filePath,
            ReadOnlySpan<string> requiredExports,
            out string           error
        )
        {
            error = string.Empty;
            try
            {
                using var stream = File.OpenRead(filePath);
                var fileLen = stream.Length;
                if (fileLen < 0x100)
                {
                    error = "Not a valid PE binary.";
                    return false;
                }

                Span<byte> dos = stackalloc byte[0x40];
                stream.ReadExactly(dos);
                if (dos[0] != (byte)'M' || dos[1] != (byte)'Z')
                {
                    error = "Not a valid PE binary.";
                    return false;
                }

                var peOffset = BitConverter.ToInt32(dos.Slice(0x3C, 4));
                if (peOffset < 0 || peOffset + 24 + 120 > fileLen)
                {
                    error = "Invalid PE header.";
                    return false;
                }

                stream.Seek(peOffset, SeekOrigin.Begin);
                Span<byte> coffAndOpt = stackalloc byte[24 + 120];
                stream.ReadExactly(coffAndOpt);
                if (coffAndOpt[0] != (byte)'P' || coffAndOpt[1] != (byte)'E' ||
                    coffAndOpt[2] != 0 || coffAndOpt[3] != 0)
                {
                    error = "Invalid PE header.";
                    return false;
                }

                var machine = BitConverter.ToUInt16(coffAndOpt.Slice(4, 2));
                var numSections = BitConverter.ToUInt16(coffAndOpt.Slice(6, 2));
                var optSize = BitConverter.ToUInt16(coffAndOpt.Slice(20, 2));
                var optMagic = BitConverter.ToUInt16(coffAndOpt.Slice(24, 2));
                if (machine != 0x8664 || optMagic != 0x20B || optSize < 120)
                {
                    error = "Expected 64-bit Windows DLL.";
                    return false;
                }

                var sectionOffset = peOffset + 24L + optSize;
                if (numSections == 0 || numSections > 128 || sectionOffset + numSections * 40L > fileLen)
                {
                    error = "Invalid PE section table.";
                    return false;
                }

                if (requiredExports.Length == 0)
                {
                    return true;
                }

                var exportRVA = BitConverter.ToUInt32(coffAndOpt.Slice(24 + 112, 4));
                if (exportRVA == 0U)
                {
                    error = "Missing PE export directory.";
                    return false;
                }

                var sections = new byte[numSections * 40];
                stream.Seek(sectionOffset, SeekOrigin.Begin);
                stream.ReadExactly(sections);

                static long RVAToStreamOffset(ReadOnlySpan<byte> secTable, int count, uint rva, long maxLen)
                {
                    for (var index = 0; index < count; index++)
                    {
                        var off = index * 40;
                        var virtualAddress = BitConverter.ToUInt32(secTable.Slice(off + 12, 4));
                        var rawSize = BitConverter.ToUInt32(secTable.Slice(off + 16, 4));
                        var rawPtr = BitConverter.ToUInt32(secTable.Slice(off + 20, 4));
                        if (rva >= virtualAddress)
                        {
                            var delta = (ulong)rva - virtualAddress;
                            if (delta < rawSize)
                            {
                                var fileOff = (long)delta + rawPtr;
                                return fileOff < maxLen ? fileOff : -1L;
                            }
                        }
                    }

                    return -1L;
                }

                var exportOff = RVAToStreamOffset(sections, numSections, exportRVA, fileLen);
                if (exportOff < 0 || exportOff + 40 > fileLen)
                {
                    error = "Invalid PE export directory.";
                    return false;
                }

                Span<byte> expDir = stackalloc byte[40];
                stream.Seek(exportOff, SeekOrigin.Begin);
                stream.ReadExactly(expDir);

                var nameCount = BitConverter.ToUInt32(expDir.Slice(24, 4));
                var namesRVA = BitConverter.ToUInt32(expDir.Slice(32, 4));
                var namesOff = RVAToStreamOffset(sections, numSections, namesRVA, fileLen);
                if (namesOff < 0 || nameCount == 0U || nameCount > 16384U || namesOff + nameCount * 4L > fileLen)
                {
                    error = "Invalid PE export name table.";
                    return false;
                }

                var nameRVABytes = new byte[nameCount * 4U];
                stream.Seek(namesOff, SeekOrigin.Begin);
                stream.ReadExactly(nameRVABytes);

                var remaining = new HashSet<string>(StringComparer.Ordinal);
                foreach (var required in requiredExports)
                {
                    remaining.Add(required);
                }

                Span<byte> nameBuf = stackalloc byte[160];
                for (var index = 0U; index < nameCount && remaining.Count > 0; index++)
                {
                    var nameRVA = BitConverter.ToUInt32(nameRVABytes, (int)(index * 4U));
                    var nameOff = RVAToStreamOffset(sections, numSections, nameRVA, fileLen);
                    if (nameOff < 0)
                    {
                        continue;
                    }

                    var toRead = (int)Math.Min(nameBuf.Length, fileLen - nameOff);
                    if (toRead <= 0)
                    {
                        continue;
                    }

                    stream.Seek(nameOff, SeekOrigin.Begin);
                    var read = stream.Read(nameBuf.Slice(0, toRead));
                    var end = nameBuf.Slice(0, read).IndexOf((byte)0);
                    if (end <= 0)
                    {
                        continue;
                    }

                    var name = Encoding.ASCII.GetString(nameBuf.Slice(0, end));
                    remaining.Remove(name);
                }

                foreach (var missing in remaining)
                {
                    error = $"Missing export '{missing}'.";
                    return false;
                }

                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        public static bool AreFileContentsEqual
        (
            string             filePath,
            ReadOnlySpan<byte> expected
        )
        {
            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length != expected.Length)
                {
                    return false;
                }

                var buffer = new byte[Math.Min(64 * 1024, Math.Max(1, expected.Length))];
                var offset = 0;
                while (offset < expected.Length)
                {
                    var read = stream.Read(buffer, 0, Math.Min(buffer.Length, expected.Length - offset));
                    if (read <= 0)
                    {
                        return false;
                    }

                    if (!buffer.AsSpan(0, read).SequenceEqual(expected.Slice(offset, read)))
                    {
                        return false;
                    }

                    offset += read;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void WriteAtomically
        (
            string targetPath,
            byte[] data
        )
        {
            // 已加载进游戏进程的共享 DLL（如 amd_fidelityfx_loader_dx12.dll）会被 Windows 锁定；内容一致时跳过覆写。
            if (File.Exists(targetPath) && AreFileContentsEqual(targetPath, data))
            {
                return;
            }

            var directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(tempPath, data);
                File.Move(tempPath, targetPath, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // 忽略临时文件清理异常。
                }
            }
        }
    }

    internal sealed unsafe class RCASPostSharpener : IDisposable
    {
        private readonly ID3D11Device*          device;
        private readonly uint                   upscaleWidth;
        private readonly uint                   upscaleHeight;
        private readonly Dictionary<nint, nint> outputUAVs = [];

        private ID3D11ComputeShader*               rcasShader;
        private FSRShaderBundle.ResourceBinding[]? rcasBindings;
        private ID3D11Buffer*                      rcasBuffer;
        private ID3D11Texture2D*                   defaultExposureTex;
        private ID3D11ShaderResourceView*          defaultExposureSRV;
        private ID3D11Texture2D*                   sharpenSourceTex;
        private ID3D11ShaderResourceView*          sharpenSourceSRV;
        private DXGI_FORMAT                        sharpenSourceFormat;
        private bool                               initFailed;

        public RCASPostSharpener
        (
            ID3D11Device* device,
            uint          upscaleWidth,
            uint          upscaleHeight
        )
        {
            this.device        = device;
            this.upscaleWidth  = upscaleWidth;
            this.upscaleHeight = upscaleHeight;
            device->AddRef();
        }

        public ID3D11Texture2D* PrepareTarget(ID3D11Texture2D* output) =>
            EnsureResources(output) ? sharpenSourceTex : null;

        public void ApplyFromCopy
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     output,
            float                sharpness
        )
        {
            if (!EnsureResources(output) || sharpenSourceTex == null)
            {
                return;
            }

            var box = new D3D11_BOX
            {
                right  = upscaleWidth,
                bottom = upscaleHeight,
                back   = 1U
            };
            context->CopySubresourceRegion((ID3D11Resource*)sharpenSourceTex, 0U, 0U, 0U, 0U, (ID3D11Resource*)output, 0U, &box);
            Dispatch(context, output, sharpness);
        }

        public void Dispatch
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     output,
            float                sharpness
        )
        {
            if (rcasShader == null || rcasBindings is null || sharpenSourceSRV == null || defaultExposureSRV == null)
            {
                return;
            }

            var outputUAV = GetOrCreateOutputUAV(output);
            var rcasConsts = FSRD3D11.BuildRCASConstants(sharpness);
            FSRD3D11.UploadConstantBuffer(context, rcasBuffer, in rcasConsts);

            var srvs = stackalloc ID3D11ShaderResourceView*[8];
            var uavs = stackalloc ID3D11UnorderedAccessView*[4];
            var cbs = stackalloc ID3D11Buffer*[4];
            new Span<nint>(srvs, 8).Clear();
            new Span<nint>(uavs, 4).Clear();
            new Span<nint>(cbs, 4).Clear();

            var srvCount = 0U;
            var uavCount = 0U;
            var cbCount = 0U;
            foreach (var binding in rcasBindings)
            {
                switch (binding.Kind)
                {
                    case FSRShaderBundle.BindingKind.SRV:
                        srvs[binding.Slot] = binding.Name == "r_rcas_input" ? sharpenSourceSRV : defaultExposureSRV;
                        srvCount           = Math.Max(srvCount, binding.Slot + 1U);
                        break;
                    case FSRShaderBundle.BindingKind.UAV:
                        uavs[binding.Slot] = outputUAV;
                        uavCount           = Math.Max(uavCount, binding.Slot + 1U);
                        break;
                    case FSRShaderBundle.BindingKind.CBuffer:
                        cbs[binding.Slot] = rcasBuffer;
                        cbCount           = Math.Max(cbCount, binding.Slot + 1U);
                        break;
                }
            }

            context->CSSetShaderResources(0U, Math.Max(1U, srvCount), srvs);
            context->CSSetUnorderedAccessViews(0U, Math.Max(1U, uavCount), uavs, null);
            context->CSSetConstantBuffers(0U, Math.Max(1U, cbCount), cbs);
            context->CSSetShader(rcasShader, null, 0U);
            context->Dispatch((upscaleWidth + 15U) / 16U, (upscaleHeight + 15U) / 16U, 1U);
            FSRD3D11.UnbindComputeStage(context);
        }

        private bool EnsureResources(ID3D11Texture2D* output)
        {
            if (initFailed || output == null)
            {
                return false;
            }

            var outDesc = FSRD3D11.GetDesc(output);
            if ((outDesc.BindFlags & (uint)D3D11_BIND_UNORDERED_ACCESS) == 0U)
            {
                return false;
            }

            try
            {
                if (rcasShader == null)
                {
                    var entry = FSRShaderBundle.Load()["rcas"];
                    rcasShader   = FSRD3D11.CreateComputeShader(device, entry.Bytecode, "rcas");
                    rcasBindings = entry.Bindings;
                    rcasBuffer   = FSRD3D11.CreateDynamicConstantBuffer(device, (uint)sizeof(FSRD3D11.RCASConstants));

                    var exposure = stackalloc float[2];
                    exposure[0]        = 0f;
                    exposure[1]        = 0f;
                    defaultExposureTex = FSRD3D11.CreateTexture(device, 1U, 1U, DXGI_FORMAT_R32G32_FLOAT, 1U, (uint)D3D11_BIND_SHADER_RESOURCE, exposure, 8U);
                    defaultExposureSRV = FSRD3D11.CreateSRV(device, defaultExposureTex);
                }

                if (sharpenSourceTex == null || sharpenSourceFormat != outDesc.Format)
                {
                    FSRD3D11.Release(sharpenSourceSRV);
                    FSRD3D11.Release(sharpenSourceTex);
                    sharpenSourceSRV    = null;
                    sharpenSourceTex    = null;
                    sharpenSourceTex    = FSRD3D11.CreateTexture(device, upscaleWidth, upscaleHeight, outDesc.Format, 1U, FSRD3D11.BIND_SRV_AND_UAV);
                    sharpenSourceSRV    = FSRD3D11.CreateSRV(device, sharpenSourceTex);
                    sharpenSourceFormat = outDesc.Format;
                }

                return true;
            }
            catch (Exception exception)
            {
                initFailed = true;
                DalamudServices.PluginLog.Warning(exception, "[FrameOptimization] RCAS post-sharpening unavailable; continuing without sharpening.");
                return false;
            }
        }

        private ID3D11UnorderedAccessView* GetOrCreateOutputUAV(ID3D11Texture2D* texture)
        {
            var key = (nint)texture;
            if (!outputUAVs.TryGetValue(key, out var uavPtr))
            {
                uavPtr          = (nint)FSRD3D11.CreateUAV(device, texture, FSRD3D11.GetDesc(texture).Format);
                outputUAVs[key] = uavPtr;
            }

            return (ID3D11UnorderedAccessView*)uavPtr;
        }

        public void Dispose()
        {
            foreach (var view in outputUAVs.Values)
            {
                FSRD3D11.Release((IUnknown*)view);
            }

            outputUAVs.Clear();
            FSRD3D11.Release(sharpenSourceSRV);
            FSRD3D11.Release(sharpenSourceTex);
            FSRD3D11.Release(defaultExposureSRV);
            FSRD3D11.Release(defaultExposureTex);
            FSRD3D11.Release(rcasBuffer);
            FSRD3D11.Release(rcasShader);
            FSRD3D11.Release(device);
            sharpenSourceSRV   = null;
            sharpenSourceTex   = null;
            defaultExposureSRV = null;
            defaultExposureTex = null;
            rcasBuffer         = null;
            rcasShader         = null;
        }
    }

    internal readonly unsafe struct D3D12TextureInput
    (
        ID3D12Resource* resource,
        DXGI_FORMAT     format,
        uint            width,
        uint            height,
        bool            unorderedAccess
    )
    {
        public ID3D12Resource* Resource        { get; } = resource;
        public DXGI_FORMAT     Format          { get; } = format;
        public uint            Width           { get; } = width;
        public uint            Height          { get; } = height;
        public bool            UnorderedAccess { get; } = unorderedAccess;
    }

    internal sealed unsafe class D3D12Twin
    (
        ID3D11Texture2D*  texture11,
        D3D12TextureInput input
    )
    {
        public ID3D11Texture2D*  Texture11 { get; } = texture11;
        public D3D12TextureInput Input     { get; } = input;
    }

    internal unsafe delegate void D3D12RecordDelegate(ID3D12GraphicsCommandList* list);

    internal unsafe interface ID3D12UpscaleBackend : IDisposable
    {
        string ActiveLabel { get; }
        bool SupportsBuiltInSharpening { get; }
        bool OldDriverWarning { get; }

        void Record
        (
            ID3D12GraphicsCommandList* list,
            in D3D12TextureInput       color,
            in D3D12TextureInput       motionVectors,
            in D3D12TextureInput       depth,
            in D3D12TextureInput       reactive,
            in D3D12TextureInput       output,
            in TemporalDispatchInput   dispatch,
            uint                       upscaleWidth,
            uint                       upscaleHeight
        );
    }

    internal unsafe interface ID3D12NeuralPass : IDisposable
    {
        string ActiveLabel { get; }
        string StatusNote { get; }
        bool IsActive { get; }

        void Prepare
        (
            D3D12InteropBridge  bridge,
            uint                activeWidth,
            uint                activeHeight,
            in EffectiveProfile profile
        );

        bool Record
        (
            ID3D12GraphicsCommandList* list,
            in D3D12TextureInput       inputColor,
            in D3D12TextureInput       depth,
            in D3D12TextureInput       motionVectors,
            in D3D12TextureInput       outputColor,
            uint                       activeWidth,
            uint                       activeHeight,
            uint                       guideWidth,
            uint                       guideHeight,
            in TemporalDispatchInput   dispatch,
            in EffectiveProfile        profile
        );
    }

    internal sealed unsafe class D3D12InteropBridge : IDisposable
    {
        public const uint MISC_SHARED_NT_HANDLE = (uint)(D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE);

        private const int  FRAME_RING_SLOTS    = 16;
        private const int  DIRECT_PRUNE_FRAMES = 120;
        private const uint GENERIC_ALL         = 0x10000000U;

        private const string DEPTH_COPY_HLSL = """
            Texture2D<float> Source : register(t0);
            RWTexture2D<float> Output : register(u0);

            [numthreads(8, 8, 1)]
            void main(uint2 id : SV_DispatchThreadID)
            {
                Output[id] = Source.Load(int3(id, 0));
            }
            """;

        private static readonly object DepthShaderGate = new();
        private static byte[]?         cachedDepthBytecode;

        private readonly ID3D11Device5*               device11;
        private readonly ID3D12Device*                device12;
        private readonly ID3D12CommandQueue*          queue;
        private readonly ID3D12Fence*                 fence12;
        private readonly ID3D11Fence*                 fence11;
        private readonly ID3D12CommandAllocator*[]    allocators = new ID3D12CommandAllocator*[FRAME_RING_SLOTS];
        private readonly ID3D12GraphicsCommandList*[] lists      = new ID3D12GraphicsCommandList*[FRAME_RING_SLOTS];
        private readonly ulong[]                      frameFence = new ulong[FRAME_RING_SLOTS];
        private readonly bool[]                       slotHasTimestamps = new bool[FRAME_RING_SLOTS];
        private readonly ID3D11ComputeShader*         depthShader;
        private readonly Dictionary<nint, D3D12Twin?> direct     = [];
        private readonly Dictionary<nint, int>        directSeen = [];

        private long                       fenceValue;
        private long                       lastSubmittedFenceValue;
        private HANDLE                     fenceWaitEvent;
        private int                        ringSlot;
        private int                        executeCount;
        private ID3D12QueryHeap*           timestampHeap;
        private ID3D12Resource*            timestampReadback;
        private ulong                      timestampFrequency;
        private ID3D11DeviceContext4*      context4;
        private ID3D11DeviceContext*       context4Source;
        private ID3D11Texture2D*           depthSource;
        private ID3D11ShaderResourceView*  depthSourceView;
        private bool                       depthSourceIsR32Float;
        private ID3D11Texture2D*           depthUAVTexture;
        private ID3D11UnorderedAccessView* depthUAV;
        private ID3D12CommandAllocator*    activeAllocator;

        public ID3D12Device* Device12 => device12;

        public ID3D12CommandQueue* CommandQueue => queue;

        public ID3D12CommandAllocator* ActiveCommandAllocator => activeAllocator;

        public bool DeviceLost => device12 == null || Win32.FAILED(device12->GetDeviceRemovedReason());

        public float LastExecuteGPUMS { get; private set; }

        public ulong LastSubmittedFenceValue => (ulong)Volatile.Read(ref lastSubmittedFenceValue);

        public D3D12InteropBridge(ID3D11Device* sourceDevice)
        {
            try
            {
                device11 = QueryInterface<ID3D11Device5>(sourceDevice, "ID3D11Device5");

                var dxgiDevice = QueryInterface<IDXGIDevice>(sourceDevice, "IDXGIDevice");
                IDXGIAdapter* adapter = null;
                var adapterHR = dxgiDevice->GetAdapter(&adapter);
                dxgiDevice->Release();
                CheckHR(adapterHR, "IDXGIDevice::GetAdapter");

                ID3D12Device* createdDevice = null;
                var createHR = DirectX.D3D12CreateDevice(
                    (IUnknown*)adapter,
                    D3D_FEATURE_LEVEL_11_0,
                    Win32.__uuidof<ID3D12Device>(),
                    (void**)&createdDevice);
                adapter->Release();
                CheckHR(createHR, "D3D12CreateDevice");
                device12 = createdDevice;

                var queueDesc = new D3D12_COMMAND_QUEUE_DESC
                {
                    Type = D3D12_COMMAND_LIST_TYPE_DIRECT
                };
                ID3D12CommandQueue* createdQueue = null;
                CheckHR(device12->CreateCommandQueue(&queueDesc, Win32.__uuidof<ID3D12CommandQueue>(), (void**)&createdQueue), "CreateCommandQueue");
                queue = createdQueue;

                ID3D12Fence* createdFence = null;
                CheckHR(device12->CreateFence(0UL, D3D12_FENCE_FLAG_SHARED, Win32.__uuidof<ID3D12Fence>(), (void**)&createdFence), "CreateFence");
                fence12 = createdFence;
                fence11 = OpenFenceOnD3D11(fence12);
                fenceWaitEvent = Win32.CreateEventW(null, Win32.FALSE, Win32.FALSE, null);

                for (var index = 0; index < FRAME_RING_SLOTS; index++)
                {
                    ID3D12CommandAllocator* allocator = null;
                    CheckHR(
                        device12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, Win32.__uuidof<ID3D12CommandAllocator>(), (void**)&allocator),
                        "CreateCommandAllocator");
                    allocators[index] = allocator;

                    ID3D12GraphicsCommandList* list = null;
                    CheckHR(
                        device12->CreateCommandList(0U, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator, null, Win32.__uuidof<ID3D12GraphicsCommandList>(), (void**)&list),
                        "CreateCommandList");
                    lists[index] = list;
                    CheckHR(list->Close(), "ID3D12GraphicsCommandList::Close");
                }

                depthShader = FSRD3D11.CreateComputeShader(sourceDevice, GetDepthCopyBytecode(), "d3d12_depth_copy");
                TryInitializeTimestampQueries();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Execute
        (
            ID3D11DeviceContext* context,
            D3D12RecordDelegate  record,
            bool                 collectTimestamps = false
        )
        {
            var ctx4 = GetContext4(context);
            executeCount++;
            if (executeCount % DIRECT_PRUNE_FRAMES == 0)
            {
                PruneDirect();
            }

            var inputSignal = (ulong)Interlocked.Increment(ref fenceValue);
            CheckHR(ctx4->Signal(fence11, inputSignal), "ID3D11DeviceContext4::Signal");
            context->Flush();

            var slot = ringSlot;
            ringSlot = (ringSlot + 1) % FRAME_RING_SLOTS;
            var failure = RecordSlot(slot, record, collectTimestamps, out var list);

            CheckHR(queue->Wait(fence12, inputSignal), "ID3D12CommandQueue::Wait");
            if (failure is null)
            {
                queue->ExecuteCommandLists(1U, (ID3D12CommandList**)&list);
            }

            var doneSignal = (ulong)Interlocked.Increment(ref fenceValue);
            CheckHR(queue->Signal(fence12, doneSignal), "ID3D12CommandQueue::Signal");
            frameFence[slot] = doneSignal;
            Volatile.Write(ref lastSubmittedFenceValue, (long)doneSignal);

            CheckHR(ctx4->Wait(fence11, doneSignal), "ID3D11DeviceContext4::Wait");
            failure?.Throw();
        }

        public ulong SignalFromD3D11(ID3D11DeviceContext* context)
        {
            var ctx4 = GetContext4(context);
            var signal = (ulong)Interlocked.Increment(ref fenceValue);
            CheckHR(ctx4->Signal(fence11, signal), "ID3D11DeviceContext4::Signal");
            context->Flush();
            return signal;
        }

        public ulong ExecuteAsyncOnD3D12
        (
            ulong               waitInputFence,
            D3D12RecordDelegate record,
            bool                collectTimestamps = false
        )
        {
            executeCount++;
            if (executeCount % DIRECT_PRUNE_FRAMES == 0)
            {
                PruneDirect();
            }

            var slot = ringSlot;
            ringSlot = (ringSlot + 1) % FRAME_RING_SLOTS;
            var failure = RecordSlot(slot, record, collectTimestamps, out var list);

            if (waitInputFence != 0UL)
            {
                CheckHR(queue->Wait(fence12, waitInputFence), "ID3D12CommandQueue::Wait");
            }

            if (failure is null)
            {
                queue->ExecuteCommandLists(1U, (ID3D12CommandList**)&list);
            }

            var doneSignal = (ulong)Interlocked.Increment(ref fenceValue);
            CheckHR(queue->Signal(fence12, doneSignal), "ID3D12CommandQueue::Signal");
            frameFence[slot] = doneSignal;
            Volatile.Write(ref lastSubmittedFenceValue, (long)doneSignal);
            failure?.Throw();
            return doneSignal;
        }

        public bool WaitForFence
        (
            ulong value,
            uint  timeoutMS
        )
        {
            if (value == 0UL || fence12 == null || DeviceLost)
            {
                return true;
            }

            if (fence12->GetCompletedValue() >= value)
            {
                return true;
            }

            if (fenceWaitEvent == HANDLE.NULL)
            {
                CPUWait(fence12, value);
                return true;
            }

            if (Win32.FAILED(fence12->SetEventOnCompletion(value, fenceWaitEvent)))
            {
                return false;
            }

            _ = Win32.WaitForSingleObject(fenceWaitEvent, timeoutMS);
            return fence12->GetCompletedValue() >= value;
        }

        public void ExecuteImmediate(D3D12RecordDelegate record)
        {
            var slot = ringSlot;
            ringSlot = (ringSlot + 1) % FRAME_RING_SLOTS;
            var failure = RecordSlot(slot, record, collectTimestamps: false, out var list);
            if (failure is not null)
            {
                failure.Throw();
            }

            queue->ExecuteCommandLists(1U, (ID3D12CommandList**)&list);
            var doneSignal = (ulong)Interlocked.Increment(ref fenceValue);
            CheckHR(queue->Signal(fence12, doneSignal), "ID3D12CommandQueue::Signal");
            frameFence[slot] = doneSignal;
            Volatile.Write(ref lastSubmittedFenceValue, (long)doneSignal);
            CPUWait(fence12, doneSignal);
        }

        public D3D12Twin? TryOpenDirect(ID3D11Texture2D* texture)
        {
            if (texture == null)
            {
                return null;
            }

            var key = (nint)texture;
            if (!direct.TryGetValue(key, out var twin))
            {
                texture->AddRef();
                direct[key] = null;

                var desc = FSRD3D11.GetDesc(texture);
                if ((desc.MiscFlags & MISC_SHARED_NT_HANDLE) == MISC_SHARED_NT_HANDLE && desc.MipLevels == 1U)
                {
                    try
                    {
                        var resource12 = OpenTextureOnD3D12(texture);
                        twin = new(
                            texture,
                            new(resource12, desc.Format, desc.Width, desc.Height, (desc.BindFlags & (uint)D3D11_BIND_UNORDERED_ACCESS) != 0U));
                        direct[key] = twin;
                    }
                    catch
                    {
                        direct[key] = null;
                    }
                }
            }

            directSeen[key] = executeCount;
            return twin;
        }

        public D3D12Twin EnsureTwin
        (
            ref D3D12Twin? slot,
            DXGI_FORMAT    format,
            uint           width,
            uint           height
        )
        {
            if (slot is not null && slot.Input.Format == format && slot.Input.Width == width && slot.Input.Height == height)
            {
                return slot;
            }

            if (slot is not null)
            {
                WaitIdle();
                ReleaseTwin(slot);
                slot = null;
            }

            slot = CreateTwin(format, width, height);
            return slot;
        }

        public D3D12Twin CreateTwin
        (
            DXGI_FORMAT format,
            uint        width,
            uint        height
        )
        {
            var texture = FSRD3D11.CreateTexture(
                (ID3D11Device*)device11,
                width,
                height,
                format,
                1U,
                FSRD3D11.BIND_SRV_AND_UAV,
                miscFlags: MISC_SHARED_NT_HANDLE);
            try
            {
                var resource12 = OpenTextureOnD3D12(texture);
                return new(texture, new(resource12, format, width, height, true));
            }
            catch
            {
                texture->Release();
                throw;
            }
        }

        public D3D12TextureInput CreateD3D12Scratch
        (
            DXGI_FORMAT           format,
            uint                  width,
            uint                  height,
            D3D12_RESOURCE_STATES initialState = D3D12_RESOURCE_STATE_COMMON
        )
        {
            var heapProps = new D3D12_HEAP_PROPERTIES(D3D12_HEAP_TYPE_DEFAULT);
            var desc = D3D12_RESOURCE_DESC.Tex2D(
                format,
                Math.Max(1U, width),
                Math.Max(1U, height),
                arraySize: 1,
                mipLevels: 1,
                flags: D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);

            ID3D12Resource* resource = null;
            CheckHR(
                device12->CreateCommittedResource(
                    &heapProps,
                    D3D12_HEAP_FLAG_NONE,
                    &desc,
                    initialState,
                    null,
                    Win32.__uuidof<ID3D12Resource>(),
                    (void**)&resource),
                $"CreateCommittedResource({format}, {width}x{height})");
            return new(resource, format, Math.Max(1U, width), Math.Max(1U, height), true);
        }

        public static void CopyTexture
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     destination,
            ID3D11Texture2D*     source,
            in D3D12TextureInput twin
        )
        {
            var srcDesc = FSRD3D11.GetDesc(source);
            var box = new D3D11_BOX
            {
                right  = Math.Min(srcDesc.Width, twin.Width),
                bottom = Math.Min(srcDesc.Height, twin.Height),
                back   = 1U
            };
            context->CopySubresourceRegion((ID3D11Resource*)destination, 0U, 0U, 0U, 0U, (ID3D11Resource*)source, 0U, &box);
        }

        public void CopyDepthToR32Float
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     source,
            D3D12Twin            depthTwin,
            uint                 width,
            uint                 height
        )
        {
            if (source != depthSource)
            {
                FSRD3D11.Release(depthSourceView);
                depthSourceView       = null;
                depthSource           = source;
                var srcFormat         = FSRD3D11.GetDesc(source).Format;
                depthSourceIsR32Float = srcFormat == DXGI_FORMAT_R32_FLOAT;
                if (!depthSourceIsR32Float)
                {
                    var readableFmt = FSRD3D11.ReadableDepthOrColorFormat(srcFormat);
                    depthSourceView = FSRD3D11.CreateSRV((ID3D11Device*)device11, source, readableFmt);
                }
            }

            if (depthSourceIsR32Float)
            {
                var srcDesc = FSRD3D11.GetDesc(source);
                var box = new D3D11_BOX
                {
                    right  = Math.Min(Math.Min(srcDesc.Width, depthTwin.Input.Width), width),
                    bottom = Math.Min(Math.Min(srcDesc.Height, depthTwin.Input.Height), height),
                    back   = 1U
                };
                context->CopySubresourceRegion((ID3D11Resource*)depthTwin.Texture11, 0U, 0U, 0U, 0U, (ID3D11Resource*)source, 0U, &box);
                return;
            }

            if (depthTwin.Texture11 != depthUAVTexture)
            {
                FSRD3D11.Release(depthUAV);
                depthUAV        = FSRD3D11.CreateUAV((ID3D11Device*)device11, depthTwin.Texture11, DXGI_FORMAT_R32_FLOAT);
                depthUAVTexture = depthTwin.Texture11;
            }

            var srv = depthSourceView;
            var uav = depthUAV;
            ID3D11ShaderResourceView* noSRV = null;
            ID3D11UnorderedAccessView* noUAV = null;

            context->CSSetShaderResources(0U, 1U, &srv);
            context->CSSetUnorderedAccessViews(0U, 1U, &uav, null);
            context->CSSetShader(depthShader, null, 0U);
            context->Dispatch((width + 7U) / 8U, (height + 7U) / 8U, 1U);
            context->CSSetUnorderedAccessViews(0U, 1U, &noUAV, null);
            context->CSSetShaderResources(0U, 1U, &noSRV);
            context->CSSetShader(null, null, 0U);
        }

        public void WaitIdle()
        {
            if (queue != null && fence12 != null && !DeviceLost)
            {
                var idleSignal = (ulong)Interlocked.Increment(ref fenceValue);
                if (Win32.SUCCEEDED(queue->Signal(fence12, idleSignal)))
                {
                    CPUWait(fence12, idleSignal);
                }
            }
        }

        public static void ReleaseTwin(D3D12Twin? twin)
        {
            if (twin is null)
            {
                return;
            }

            FSRD3D11.Release(twin.Input.Resource);
            FSRD3D11.Release(twin.Texture11);
        }

        public static void ReleaseScratch(ref D3D12TextureInput scratch)
        {
            FSRD3D11.Release(scratch.Resource);
            scratch = default;
        }

        private void TryInitializeTimestampQueries()
        {
            try
            {
                ulong freq = 0UL;
                if (Win32.FAILED(queue->GetTimestampFrequency(&freq)) || freq == 0UL)
                {
                    return;
                }

                var heapDesc = new D3D12_QUERY_HEAP_DESC
                {
                    Type  = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_TIMESTAMP,
                    Count = FRAME_RING_SLOTS * 2U
                };
                ID3D12QueryHeap* heap = null;
                if (Win32.FAILED(device12->CreateQueryHeap(&heapDesc, Win32.__uuidof<ID3D12QueryHeap>(), (void**)&heap)) || heap == null)
                {
                    return;
                }

                var heapProps = new D3D12_HEAP_PROPERTIES(D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK);
                var bufDesc = D3D12_RESOURCE_DESC.Buffer((ulong)(FRAME_RING_SLOTS * 2 * sizeof(ulong)));
                ID3D12Resource* readback = null;
                if (Win32.FAILED(device12->CreateCommittedResource(
                    &heapProps,
                    D3D12_HEAP_FLAG_NONE,
                    &bufDesc,
                    D3D12_RESOURCE_STATE_COPY_DEST,
                    null,
                    Win32.__uuidof<ID3D12Resource>(),
                    (void**)&readback)) || readback == null)
                {
                    heap->Release();
                    return;
                }

                timestampFrequency = freq;
                timestampHeap      = heap;
                timestampReadback  = readback;
            }
            catch
            {
                FSRD3D11.Release(timestampReadback);
                FSRD3D11.Release(timestampHeap);
                timestampReadback  = null;
                timestampHeap      = null;
                timestampFrequency = 0UL;
            }
        }

        private void ReadSlotTimestamps(int slot)
        {
            if (!slotHasTimestamps[slot])
            {
                return;
            }

            slotHasTimestamps[slot] = false;
            if (timestampReadback == null || timestampFrequency == 0UL)
            {
                return;
            }

            var byteOffset = (nuint)(slot * 2 * sizeof(ulong));
            var readRange = new D3D12_RANGE
            {
                Begin = byteOffset,
                End   = byteOffset + (nuint)(2 * sizeof(ulong))
            };
            void* mapped = null;
            if (Win32.FAILED(timestampReadback->Map(0U, &readRange, &mapped)) || mapped == null)
            {
                return;
            }

            try
            {
                var stamps = (ulong*)((byte*)mapped + byteOffset);
                var start = stamps[0];
                var end = stamps[1];
                if (end > start)
                {
                    LastExecuteGPUMS = (float)((end - start) * 1000.0 / timestampFrequency);
                }
            }
            finally
            {
                var emptyWrite = default(D3D12_RANGE);
                timestampReadback->Unmap(0U, &emptyWrite);
            }
        }

        private ExceptionDispatchInfo? RecordSlot
        (
            int                            slot,
            D3D12RecordDelegate            record,
            bool                           collectTimestamps,
            out ID3D12GraphicsCommandList* list
        )
        {
            list = lists[slot];
            CPUWait(fence12, frameFence[slot]);
            ReadSlotTimestamps(slot);
            CheckHR(allocators[slot]->Reset(), "ID3D12CommandAllocator::Reset");
            CheckHR(list->Reset(allocators[slot], null), "ID3D12GraphicsCommandList::Reset");

            var emitTimestamps = collectTimestamps && timestampHeap != null && timestampReadback != null;
            if (emitTimestamps)
            {
                list->EndQuery(timestampHeap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, (uint)(slot * 2));
            }

            activeAllocator = allocators[slot];
            ExceptionDispatchInfo? failure = null;
            try
            {
                record(list);
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                activeAllocator = null;
                if (emitTimestamps && failure is null)
                {
                    list->EndQuery(timestampHeap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, (uint)(slot * 2 + 1));
                    list->ResolveQueryData(
                        timestampHeap,
                        D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP,
                        (uint)(slot * 2),
                        2U,
                        timestampReadback,
                        (ulong)(slot * 2 * sizeof(ulong)));
                    slotHasTimestamps[slot] = true;
                }

                CheckHR(list->Close(), "ID3D12GraphicsCommandList::Close");
            }

            return failure;
        }

        private ID3D11DeviceContext4* GetContext4(ID3D11DeviceContext* context)
        {
            if (context != context4Source)
            {
                FSRD3D11.Release(context4);
                context4       = QueryInterface<ID3D11DeviceContext4>(context, "ID3D11DeviceContext4");
                context4Source = context;
            }

            return context4;
        }

        private ID3D11Fence* OpenFenceOnD3D11(ID3D12Fence* fence)
        {
            HANDLE handle = HANDLE.NULL;
            CheckHR(device12->CreateSharedHandle((ID3D12DeviceChild*)fence, null, GENERIC_ALL, null, &handle), "CreateSharedHandle(Fence)");
            ID3D11Fence* opened = null;
            var hr = device11->OpenSharedFence(handle, Win32.__uuidof<ID3D11Fence>(), (void**)&opened);
            Win32.CloseHandle(handle);
            CheckHR(hr, "OpenSharedFence");
            return opened;
        }

        private ID3D12Resource* OpenTextureOnD3D12(ID3D11Texture2D* texture)
        {
            var shared = QueryInterface<IDXGIResource1>(texture, "IDXGIResource1");
            HANDLE handle = HANDLE.NULL;
            var handleHR = shared->CreateSharedHandle(null, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, null, &handle);
            shared->Release();
            CheckHR(handleHR, "IDXGIResource1::CreateSharedHandle");

            ID3D12Resource* resource = null;
            var openHR = device12->OpenSharedHandle(handle, Win32.__uuidof<ID3D12Resource>(), (void**)&resource);
            Win32.CloseHandle(handle);
            CheckHR(openHR, "ID3D12Device::OpenSharedHandle");
            return resource;
        }

        private void PruneDirect()
        {
            List<nint>? stale = null;
            foreach (var (texture, seen) in directSeen)
            {
                if (executeCount - seen >= DIRECT_PRUNE_FRAMES)
                {
                    stale ??= [];
                    stale.Add(texture);
                }
            }

            if (stale is null)
            {
                return;
            }

            foreach (var texture in stale)
            {
                ReleaseDirectEntry(texture);
            }
        }

        private void ReleaseDirectEntry(nint texture)
        {
            if (direct.TryGetValue(texture, out var twin) && twin is not null)
            {
                FSRD3D11.Release(twin.Input.Resource);
            }

            FSRD3D11.Release((ID3D11Texture2D*)texture);
            direct.Remove(texture);
            directSeen.Remove(texture);
        }

        private static void CPUWait
        (
            ID3D12Fence* fence,
            ulong        value
        )
        {
            if (value != 0UL && fence->GetCompletedValue() < value)
            {
                CheckHR(fence->SetEventOnCompletion(value, HANDLE.NULL), "ID3D12Fence::SetEventOnCompletion");
            }
        }

        private static T* QueryInterface<T>
        (
            void*  source,
            string name
        ) where T : unmanaged, IUnknown.Interface
        {
            T* result = null;
            var hr = ((IUnknown*)source)->QueryInterface(Win32.__uuidof<T>(), (void**)&result);
            if (Win32.FAILED(hr) || result == null)
            {
                throw new InvalidOperationException($"QueryInterface<{name}> failed: 0x{hr.Value:X8}");
            }

            return result;
        }

        private static void CheckHR
        (
            HRESULT hr,
            string  operation
        )
        {
            if (Win32.FAILED(hr))
            {
                throw new InvalidOperationException($"{operation} failed: 0x{hr.Value:X8}");
            }
        }

        private static byte[] GetDepthCopyBytecode()
        {
            lock (DepthShaderGate)
            {
                if (cachedDepthBytecode is { Length: > 0 })
                {
                    return cachedDepthBytecode;
                }

                ID3DBlob* code = null;
                ID3DBlob* err = null;
                try
                {
                    var srcBytes = Encoding.ASCII.GetBytes(DEPTH_COPY_HLSL);
                    var entryBytes = "main\0"u8.ToArray();
                    var targetBytes = "cs_5_0\0"u8.ToArray();

                    HRESULT hr;
                    fixed (byte* srcPtr = srcBytes)
                    fixed (byte* entryPtr = entryBytes)
                    fixed (byte* targetPtr = targetBytes)
                    {
                        hr = DirectX.D3DCompile(
                            srcPtr,
                            (nuint)srcBytes.Length,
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
                        throw new InvalidOperationException($"Depth copy shader compile failed (0x{hr.Value:X8}): {message}");
                    }

                    var bytecode = new byte[(int)code->GetBufferSize()];
                    new ReadOnlySpan<byte>(code->GetBufferPointer(), bytecode.Length).CopyTo(bytecode);
                    cachedDepthBytecode = bytecode;
                    return bytecode;
                }
                finally
                {
                    FSRD3D11.Release(code);
                    FSRD3D11.Release(err);
                }
            }
        }

        public void Dispose()
        {
            WaitIdle();
            foreach (var texture in new List<nint>(direct.Keys))
            {
                ReleaseDirectEntry(texture);
            }

            for (var index = 0; index < FRAME_RING_SLOTS; index++)
            {
                FSRD3D11.Release(lists[index]);
                lists[index] = null;
                FSRD3D11.Release(allocators[index]);
                allocators[index] = null;
            }

            FSRD3D11.Release(timestampReadback);
            FSRD3D11.Release(timestampHeap);
            FSRD3D11.Release(depthUAV);
            FSRD3D11.Release(depthSourceView);
            FSRD3D11.Release(depthShader);
            FSRD3D11.Release(context4);
            FSRD3D11.Release(fence11);
            FSRD3D11.Release(fence12);
            if (fenceWaitEvent != HANDLE.NULL)
            {
                Win32.CloseHandle(fenceWaitEvent);
                fenceWaitEvent = HANDLE.NULL;
            }
            FSRD3D11.Release(queue);
            FSRD3D11.Release(device12);
            FSRD3D11.Release(device11);
            timestampReadback     = null;
            timestampHeap         = null;
            timestampFrequency    = 0UL;
            depthUAV              = null;
            depthSourceView = null;
            context4        = null;
            context4Source        = null;
            depthSource           = null;
            depthSourceIsR32Float = false;
            depthUAVTexture       = null;
        }
    }

    internal sealed unsafe class D3D12PipelineUpscaler : ITemporalUpscaler
    {
        private readonly D3D12InteropBridge     bridge;
        private readonly ID3D12UpscaleBackend   backend;
        private readonly ID3D12NeuralPass?      neuralPass;
        private readonly RCASPostSharpener?     rcasSharpener;
        private readonly Func<EffectiveProfile> profileProvider;

        private D3D12Twin?        colorTwin;
        private D3D12Twin?        depthTwin;
        private D3D12Twin?        motionVectorsTwin;
        private D3D12Twin?        outputTwin;
        private D3D12TextureInput neuralScratch;
        private DXGI_FORMAT       neuralScratchFormat;
        private uint              neuralScratchWidth;
        private uint              neuralScratchHeight;

        public uint MaxRenderWidth { get; }

        public uint MaxRenderHeight { get; }

        public uint UpscaleWidth { get; }

        public uint UpscaleHeight { get; }

        public string ActiveLabel => backend.ActiveLabel;

        public bool OldDriverWarning => backend.OldDriverWarning;

        public string NeuralStatus => neuralPass is null
            ? string.Empty
            : neuralPass.IsActive
                ? neuralPass.ActiveLabel
                : neuralPass.StatusNote;

        public D3D12PipelineUpscaler
        (
            ID3D11Device*                                   device,
            uint                                            maxRenderWidth,
            uint                                            maxRenderHeight,
            uint                                            upscaleWidth,
            uint                                            upscaleHeight,
            Func<EffectiveProfile>                          profileProvider,
            Func<D3D12InteropBridge, ID3D12UpscaleBackend>  createBackend,
            Func<D3D12InteropBridge, ID3D12NeuralPass?>?    createNeuralPass = null
        )
        {
            MaxRenderWidth       = maxRenderWidth;
            MaxRenderHeight      = maxRenderHeight;
            UpscaleWidth         = upscaleWidth;
            UpscaleHeight        = upscaleHeight;
            this.profileProvider = profileProvider;

            bridge = new(device);
            try
            {
                backend = createBackend(bridge);
                if (!backend.SupportsBuiltInSharpening)
                {
                    rcasSharpener = new(device, upscaleWidth, upscaleHeight);
                }

                if (createNeuralPass is not null)
                {
                    neuralPass = createNeuralPass(bridge);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispatch
        (
            ID3D11DeviceContext*     context,
            in TemporalDispatchInput input
        )
        {
            if (bridge.DeviceLost)
            {
                throw new InvalidOperationException("D3D12 interop device lost.");
            }

            var directColor = bridge.TryOpenDirect(input.Color);
            var directMV = bridge.TryOpenDirect(input.MotionVectors);
            var directOutput = bridge.TryOpenDirect(input.Output);

            var colorFmt = FSRD3D11.GetDesc(input.Color).Format;
            var mvFmt = FSRD3D11.GetDesc(input.MotionVectors).Format;
            var outFmt = FSRD3D11.GetDesc(input.Output).Format;

            var colorTarget = directColor ?? EnsureTwin(ref colorTwin, colorFmt, MaxRenderWidth, MaxRenderHeight);
            var mvTarget = directMV ?? EnsureTwin(ref motionVectorsTwin, mvFmt, MaxRenderWidth, MaxRenderHeight);
            var outputTarget = directOutput ?? EnsureTwin(ref outputTwin, outFmt, UpscaleWidth, UpscaleHeight);
            var depthTarget = EnsureTwin(ref depthTwin, DXGI_FORMAT_R32_FLOAT, MaxRenderWidth, MaxRenderHeight);

            var reactiveInput = input.Reactive != null && bridge.TryOpenDirect(input.Reactive) is { } reactiveTwin
                ? reactiveTwin.Input
                : default;

            if (directColor is null)
            {
                D3D12InteropBridge.CopyTexture(context, colorTarget.Texture11, input.Color, colorTarget.Input);
            }

            if (directMV is null)
            {
                D3D12InteropBridge.CopyTexture(context, mvTarget.Texture11, input.MotionVectors, mvTarget.Input);
            }

            bridge.CopyDepthToR32Float(context, input.Depth, depthTarget, MaxRenderWidth, MaxRenderHeight);

            var profile = profileProvider();
            var dispatchCopy = input;
            var wantNeural = neuralPass is not null && profile.EnableDLSS5Neural;
            var neuralPre = wantNeural && profile.DLSS5Stage == DLSS5Placement.PreUpscale;
            var neuralPost = wantNeural && profile.DLSS5Stage == DLSS5Placement.PostUpscale;
            if (wantNeural)
            {
                var nrW = neuralPre ? dispatchCopy.RenderWidth : UpscaleWidth;
                var nrH = neuralPre ? dispatchCopy.RenderHeight : UpscaleHeight;
                neuralPass!.Prepare(bridge, nrW, nrH, in profile);
                if (!neuralPass.IsActive)
                {
                    neuralPre  = false;
                    neuralPost = false;
                }
            }

            D3D12TextureInput scratch = default;
            if (neuralPre)
            {
                scratch = EnsureNeuralScratch(colorTarget.Input.Format, colorTarget.Input.Width, colorTarget.Input.Height);
            }
            else if (neuralPost)
            {
                scratch = EnsureNeuralScratch(outputTarget.Input.Format, outputTarget.Input.Width, outputTarget.Input.Height);
            }

            var upW = UpscaleWidth;
            var upH = UpscaleHeight;
            bridge.Execute(
                context,
                list =>
                {
                    var srColorInput = colorTarget.Input;
                    if (neuralPre && scratch.Resource != null &&
                        neuralPass!.Record(
                            list,
                            colorTarget.Input,
                            depthTarget.Input,
                            mvTarget.Input,
                            scratch,
                            dispatchCopy.RenderWidth,
                            dispatchCopy.RenderHeight,
                            dispatchCopy.RenderWidth,
                            dispatchCopy.RenderHeight,
                            in dispatchCopy,
                            in profile))
                    {
                        srColorInput = scratch;
                    }

                    if (neuralPost && scratch.Resource != null)
                    {
                        backend.Record(
                            list,
                            srColorInput,
                            mvTarget.Input,
                            depthTarget.Input,
                            reactiveInput,
                            scratch,
                            in dispatchCopy,
                            upW,
                            upH);

                        if (!neuralPass!.Record(
                                list,
                                scratch,
                                depthTarget.Input,
                                mvTarget.Input,
                                outputTarget.Input,
                                upW,
                                upH,
                                dispatchCopy.RenderWidth,
                                dispatchCopy.RenderHeight,
                                in dispatchCopy,
                                in profile))
                        {
                            CopyResource12(list, outputTarget.Input.Resource, scratch.Resource);
                        }
                    }
                    else
                    {
                        backend.Record(
                            list,
                            srColorInput,
                            mvTarget.Input,
                            depthTarget.Input,
                            reactiveInput,
                            outputTarget.Input,
                            in dispatchCopy,
                            upW,
                            upH);
                    }
                });

            var wantPostSharpen = !backend.SupportsBuiltInSharpening &&
                rcasSharpener is not null &&
                input.Sharpen &&
                input.Sharpness > 0.001f;

            if (wantPostSharpen)
            {
                var rcasInput = rcasSharpener!.PrepareTarget(input.Output);
                if (rcasInput != null)
                {
                    if (directOutput is null)
                    {
                        D3D12InteropBridge.CopyTexture(context, rcasInput, outputTarget.Texture11, outputTarget.Input);
                        rcasSharpener.Dispatch(context, input.Output, input.Sharpness);
                    }
                    else
                    {
                        rcasSharpener.ApplyFromCopy(context, input.Output, input.Sharpness);
                    }

                    return;
                }
            }

            if (directOutput is null)
            {
                D3D12InteropBridge.CopyTexture(context, input.Output, outputTarget.Texture11, outputTarget.Input);
            }
        }

        private D3D12Twin EnsureTwin
        (
            ref D3D12Twin? slot,
            DXGI_FORMAT    format,
            uint           width,
            uint           height
        )
        {
            if (slot is not null &&
                slot.Input.Format == format &&
                slot.Input.Width == width &&
                slot.Input.Height == height)
            {
                return slot;
            }

            if (slot is not null)
            {
                bridge.WaitIdle();
                D3D12InteropBridge.ReleaseTwin(slot);
                slot = null;
            }

            slot = bridge.CreateTwin(format, width, height);
            return slot;
        }

        private D3D12TextureInput EnsureNeuralScratch
        (
            DXGI_FORMAT format,
            uint        width,
            uint        height
        )
        {
            if (neuralScratch.Resource != null &&
                neuralScratchFormat == format &&
                neuralScratchWidth == width &&
                neuralScratchHeight == height)
            {
                return neuralScratch;
            }

            if (neuralScratch.Resource != null)
            {
                bridge.WaitIdle();
                D3D12InteropBridge.ReleaseScratch(ref neuralScratch);
            }

            neuralScratch       = bridge.CreateD3D12Scratch(format, width, height);
            neuralScratchFormat = format;
            neuralScratchWidth  = width;
            neuralScratchHeight = height;
            return neuralScratch;
        }

        private static void CopyResource12
        (
            ID3D12GraphicsCommandList* list,
            ID3D12Resource*            destination,
            ID3D12Resource*            source
        )
        {
            var pre = stackalloc D3D12_RESOURCE_BARRIER[2]
            {
                D3D12_RESOURCE_BARRIER.InitTransition(source, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_SOURCE),
                D3D12_RESOURCE_BARRIER.InitTransition(destination, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST)
            };
            list->ResourceBarrier(2U, pre);
            list->CopyResource(destination, source);
            var post = stackalloc D3D12_RESOURCE_BARRIER[2]
            {
                D3D12_RESOURCE_BARRIER.InitTransition(source, D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_COMMON),
                D3D12_RESOURCE_BARRIER.InitTransition(destination, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON)
            };
            list->ResourceBarrier(2U, post);
        }

        public void Dispose()
        {
            bridge.WaitIdle();
            neuralPass?.Dispose();
            backend.Dispose();
            D3D12InteropBridge.ReleaseScratch(ref neuralScratch);
            D3D12InteropBridge.ReleaseTwin(colorTwin);
            D3D12InteropBridge.ReleaseTwin(depthTwin);
            D3D12InteropBridge.ReleaseTwin(motionVectorsTwin);
            D3D12InteropBridge.ReleaseTwin(outputTwin);
            colorTwin         = null;
            depthTwin         = null;
            motionVectorsTwin = null;
            outputTwin        = null;
            rcasSharpener?.Dispose();
            bridge.Dispose();
        }
    }

    internal sealed unsafe class SupersampleDownsampler : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DownsampleConstants
        {
            public float SourceScaleX;
            public float SourceScaleY;
            public float OutputSizeInvX;
            public float OutputSizeInvY;
            public uint  OutputWidth;
            public uint  OutputHeight;
            public uint  Pad0;
            public uint  Pad1;
        }

        private const string DOWNSAMPLE_HLSL = """
            Texture2D<float4> Source : register(t0);
            RWTexture2D<float4> Output : register(u0);
            SamplerState LinearClamp : register(s0);

            cbuffer Constants : register(b0)
            {
                float2 SourceScale;
                float2 OutputSizeInv;
                uint2 OutputSize;
                uint2 Pad;
            };

            [numthreads(8, 8, 1)]
            void CS(uint2 id : SV_DispatchThreadID)
            {
                if (any(id >= OutputSize))
                    return;

                float2 uv = (id + 0.5f) * OutputSizeInv * SourceScale;
                float2 offset = 0.25f * OutputSizeInv * SourceScale;
                float4 color = Source.SampleLevel(LinearClamp, uv + float2(-offset.x, -offset.y), 0);
                color += Source.SampleLevel(LinearClamp, uv + float2(offset.x, -offset.y), 0);
                color += Source.SampleLevel(LinearClamp, uv + float2(-offset.x, offset.y), 0);
                color += Source.SampleLevel(LinearClamp, uv + float2(offset.x, offset.y), 0);
                Output[id] = color * 0.25f;
            }
            """;

        private static readonly object ShaderGate = new();
        private static byte[]?         cachedBytecode;

        private readonly ID3D11Device*          device;
        private readonly uint                   intermediateWidth;
        private readonly uint                   intermediateHeight;
        private readonly ID3D11ComputeShader*   shader;
        private readonly ID3D11Buffer*          constantBuffer;
        private readonly ID3D11SamplerState*    linearSampler;
        private readonly Dictionary<nint, nint> outputUAVs = [];

        private ID3D11Texture2D*          intermediate;
        private ID3D11ShaderResourceView* intermediateSRV;
        private DXGI_FORMAT               intermediateFormat;

        public SupersampleDownsampler
        (
            ID3D11Device* device,
            uint          width,
            uint          height
        )
        {
            this.device        = device;
            intermediateWidth  = width;
            intermediateHeight = height;
            device->AddRef();

            try
            {
                var bytecode = GetCompiledBytecode();
                ID3D11ComputeShader* cs = null;
                fixed (byte* ptr = bytecode)
                {
                    var hr = device->CreateComputeShader(ptr, (nuint)bytecode.Length, null, &cs);
                    if (Win32.FAILED(hr) || cs == null)
                    {
                        throw new InvalidOperationException($"CreateComputeShader(SupersampleDownsample) failed: 0x{hr.Value:X8}");
                    }
                }

                shader         = cs;
                constantBuffer = FSRD3D11.CreateDynamicConstantBuffer(device, (uint)sizeof(DownsampleConstants));
                linearSampler  = FSRD3D11.CreateClampedSampler(device, linear: true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal static byte[] GetCompiledBytecode()
        {
            lock (ShaderGate)
            {
                if (cachedBytecode is not null)
                {
                    return cachedBytecode;
                }

                var source = Encoding.ASCII.GetBytes(DOWNSAMPLE_HLSL);
                var entry = "CS\0"u8;
                var target = "cs_5_0\0"u8;
                ID3DBlob* code = null;
                ID3DBlob* errors = null;
                try
                {
                    int hr;
                    fixed (byte* srcPtr = source)
                    fixed (byte* entryPtr = entry)
                    fixed (byte* targetPtr = target)
                    {
                        hr = D3DCompile(srcPtr, (nuint)source.Length, null, null, null, entryPtr, targetPtr, 0U, 0U, &code, &errors);
                    }

                    if (hr < 0 || code == null)
                    {
                        var errText = errors != null ? Marshal.PtrToStringAnsi((nint)errors->GetBufferPointer()) : null;
                        throw new InvalidOperationException($"D3DCompile(SupersampleDownsample) failed: 0x{hr:X8} {errText}");
                    }

                    var length = (int)code->GetBufferSize();
                    var bytes = new byte[length];
                    Marshal.Copy((nint)code->GetBufferPointer(), bytes, 0, length);
                    cachedBytecode = bytes;
                    return bytes;
                }
                finally
                {
                    if (code != null)
                    {
                        code->Release();
                    }

                    if (errors != null)
                    {
                        errors->Release();
                    }
                }
            }
        }

        public ID3D11Texture2D* EnsureIntermediate(DXGI_FORMAT format)
        {
            var effectiveFormat = format == DXGI_FORMAT_UNKNOWN ? DXGI_FORMAT_R16G16B16A16_FLOAT : format;
            if (intermediate != null && intermediateFormat == effectiveFormat)
            {
                return intermediate;
            }

            FSRD3D11.Release(intermediateSRV);
            FSRD3D11.Release(intermediate);
            intermediateSRV    = null;
            intermediate       = null;
            intermediateFormat = effectiveFormat;

            intermediate    = FSRD3D11.CreateTexture(
                device,
                intermediateWidth,
                intermediateHeight,
                effectiveFormat,
                1U,
                (uint)(D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS));
            intermediateSRV = FSRD3D11.CreateSRV(device, intermediate, effectiveFormat);
            return intermediate;
        }

        public void Dispatch
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     source,
            uint                 sourceWidth,
            uint                 sourceHeight,
            ID3D11Texture2D*     output,
            uint                 outputWidth,
            uint                 outputHeight
        )
        {
            if (shader == null || intermediateSRV == null || source != intermediate || outputWidth == 0U || outputHeight == 0U)
            {
                return;
            }

            var srcDesc = FSRD3D11.GetDesc(source);
            var constants = new DownsampleConstants
            {
                SourceScaleX   = sourceWidth / (float)Math.Max(1U, srcDesc.Width),
                SourceScaleY   = sourceHeight / (float)Math.Max(1U, srcDesc.Height),
                OutputSizeInvX = 1.0f / outputWidth,
                OutputSizeInvY = 1.0f / outputHeight,
                OutputWidth    = outputWidth,
                OutputHeight   = outputHeight
            };
            FSRD3D11.UploadConstantBuffer(context, constantBuffer, in constants);

            var uav = GetOrCreateOutputUAV(output);
            var srv = intermediateSRV;
            var cb = constantBuffer;
            var sampler = linearSampler;
            ID3D11ShaderResourceView* nullSRV = null;
            ID3D11UnorderedAccessView* nullUAV = null;

            context->CSSetShaderResources(0U, 1U, &srv);
            context->CSSetUnorderedAccessViews(0U, 1U, &uav, null);
            context->CSSetConstantBuffers(0U, 1U, &cb);
            context->CSSetSamplers(0U, 1U, &sampler);
            context->CSSetShader(shader, null, 0U);
            context->Dispatch((outputWidth + 7U) / 8U, (outputHeight + 7U) / 8U, 1U);

            context->CSSetUnorderedAccessViews(0U, 1U, &nullUAV, null);
            context->CSSetShaderResources(0U, 1U, &nullSRV);
            context->CSSetShader(null, null, 0U);
        }

        private ID3D11UnorderedAccessView* GetOrCreateOutputUAV(ID3D11Texture2D* output)
        {
            var key = (nint)output;
            if (outputUAVs.TryGetValue(key, out var cached))
            {
                return (ID3D11UnorderedAccessView*)cached;
            }

            var desc = FSRD3D11.GetDesc(output);
            var uav = FSRD3D11.CreateUAV(device, output, desc.Format);
            outputUAVs[key] = (nint)uav;
            return uav;
        }

        [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
        private static extern int D3DCompile
        (
            byte*      pSrcData,
            nuint      srcDataSize,
            byte*      pSourceName,
            void*      pDefines,
            void*      pInclude,
            byte*      pEntrypoint,
            byte*      pTarget,
            uint       flags1,
            uint       flags2,
            ID3DBlob** ppCode,
            ID3DBlob** ppErrorMsgs
        );

        public void Dispose()
        {
            foreach (var uav in outputUAVs.Values)
            {
                FSRD3D11.Release((ID3D11UnorderedAccessView*)uav);
            }

            outputUAVs.Clear();
            FSRD3D11.Release(intermediateSRV);
            FSRD3D11.Release(intermediate);
            FSRD3D11.Release(linearSampler);
            FSRD3D11.Release(constantBuffer);
            FSRD3D11.Release(shader);
            FSRD3D11.Release(device);
            intermediateSRV = null;
            intermediate    = null;
        }
    }
}
