using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using OmenTools.Interop.Game.Models;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal sealed record ResolvedNativeLayout
    (
        nint UpdateSettingsAddress,
        nint SwapChainPresentAddress,
        nint RangeCallbackAddress,
        nint CreateFeatureAddress,
        nint EvaluateAddress,
        int? DLSSPresetOffset,
        int? DLSSUseRezoScaleOffset,
        int? RTMAppliedHeightOffset,
        int? RTMDynamicActiveFlagOffset,
        int? DeviceFullscreenOffset,
        int? EvalOutputTextureOffset,
        int? EvalDLSSOffset,
        int? EvalRenderDimensionsOffset
    )
    {
        public bool IsComplete =>
            UpdateSettingsAddress != nint.Zero &&
            SwapChainPresentAddress != nint.Zero &&
            RangeCallbackAddress != nint.Zero &&
            CreateFeatureAddress != nint.Zero &&
            EvaluateAddress != nint.Zero &&
            DLSSPresetOffset.HasValue &&
            DLSSUseRezoScaleOffset.HasValue &&
            RTMAppliedHeightOffset.HasValue &&
            RTMDynamicActiveFlagOffset.HasValue &&
            DeviceFullscreenOffset.HasValue &&
            EvalOutputTextureOffset.HasValue &&
            EvalDLSSOffset.HasValue &&
            EvalRenderDimensionsOffset.HasValue;
    }

    internal readonly record struct FFCSAnchors
    (
        int UpdateSettingsRVA,
        int SwapChainPresentRVA,
        int GraphicsConfigInstanceRVA,
        int RTMInstanceRVA,
        int RenderSizeCallbackRVA,
        int DLSSStructSize,
        int DLSSRequestedOffset,
        int DLSSSettingsSize,
        int DLSSAppliedOptimalOffset,
        int DLSSAppliedMinOffset,
        int DLSSAppliedMaxOffset,
        int DLSSNGXParametersOffset,
        int DLSSNGXFeatureOffset,
        int DLSSFlagsOffset,
        int GraphicsConfigRezoScaleOffset,
        int DeviceFrameRateLimitPresentOffset,
        int DeviceIDOffset,
        int DeviceHWNDOffset,
        int RTMRenderHeightOffset,
        int RTMMaxRenderHeightOffset,
        int RTMMinRenderHeightOffset,
        int RTMRenderSizeCallbackOffset,
        int TextureMipRenderTargetsOffset
    );

    internal static unsafe class NativeLayoutResolver
    {
        // 仅当 PE/.pdata/NGX 字符串与 FFCS 交叉引用主路径未命中时使用的宽松通配兜底特征码。
        private static readonly CompSig UpdateSettingsFallbackSig = new(
            "40 57 41 56 48 83 EC ?? F6 81 ?? ?? 00 00 01 4C 8B F2 48 8B F9");

        private static readonly CompSig SwapChainPresentFallbackSig = new(
            "4C 8B DC 53 57 41 57 48 81 EC ?? 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4");

        private static readonly CompSig RangeCallbackFallbackSig = new(
            "48 89 5C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 41 56 48 83 EC ?? 48 8B 05 ?? ?? ?? ?? 49 8B F9 49 8B F0");

        private static readonly CompSig CreateFeatureFallbackSig = new(
            "40 56 48 83 EC ?? F6 81 ?? ?? 00 00 01 48 8B F1 75 ?? 32 C0 48 83 C4 ??");

        private static readonly CompSig EvaluateFallbackSig = new(
            "40 55 53 48 8D AC 24 ?? ?? ?? ?? 48 81 EC ?? ?? 00 00 48 8B 05 ?? ?? ?? ?? 48 8B D9");

        private static readonly byte[][] NGXPresetStrings =
        [
            "DLSS.Hint.Render.Preset.DLAA\0"u8.ToArray(),
            "DLSS.Hint.Render.Preset.Quality\0"u8.ToArray(),
            "DLSS.Hint.Render.Preset.Balanced\0"u8.ToArray(),
            "DLSS.Hint.Render.Preset.Performance\0"u8.ToArray(),
            "DLSS.Hint.Render.Preset.UltraPerformance\0"u8.ToArray()
        ];

        private static readonly byte[] NGXBiasMaskString = "DLSS.Input.Bias.Current.Color.Mask\0"u8.ToArray();
        private static readonly byte[] NGXJitterXString  = "Jitter.Offset.X\0"u8.ToArray();

        private const int MAX_FUNCTION_BYTES = 0x8000;

        private readonly record struct SectionInfo
        (
            int VirtualAddress,
            int VirtualSize
        );

        private readonly ref struct PEImageView
        {
            private readonly ReadOnlySpan<byte> buffer;
            private readonly SectionInfo[]      sections;

            public nint BaseAddress { get; }

            public uint SizeOfImage { get; }

            public int TextRVA { get; }

            public int TextLength { get; }

            public int RDataRVA { get; }

            public int RDataLength { get; }

            public int PDataRVA { get; }

            public int PDataEntryCount { get; }

            private PEImageView
            (
                ReadOnlySpan<byte> buffer,
                SectionInfo[]      sections,
                nint               baseAddress,
                uint               sizeOfImage,
                int                textRVA,
                int                textLength,
                int                rdataRVA,
                int                rdataLength,
                int                pdataRVA,
                int                pdataEntryCount
            )
            {
                this.buffer     = buffer;
                this.sections   = sections;
                BaseAddress     = baseAddress;
                SizeOfImage     = sizeOfImage;
                TextRVA         = textRVA;
                TextLength      = textLength;
                RDataRVA        = rdataRVA;
                RDataLength     = rdataLength;
                PDataRVA        = pdataRVA;
                PDataEntryCount = pdataEntryCount;
            }

            public static bool TryFromMappedMemory
            (
                nint            baseAddress,
                int             moduleMemorySize,
                out PEImageView view
            )
            {
                view = default;
                if (baseAddress == nint.Zero || moduleMemorySize < 0x1000)
                {
                    return false;
                }

                var data = new ReadOnlySpan<byte>((void*)baseAddress, moduleMemorySize);
                if (BinaryPrimitives.ReadUInt16LittleEndian(data) != 0x5A4D)
                {
                    return false;
                }

                var peOffset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0x3C, 4));
                if (peOffset < 0x40 || peOffset + 0x108 > data.Length)
                {
                    return false;
                }

                if (BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(peOffset, 4)) != 0x00004550U)
                {
                    return false;
                }

                var sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(peOffset + 6, 2));
                var optHeaderSize = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(peOffset + 20, 2));
                var optOffset = peOffset + 24;
                if (optHeaderSize < 0x80 || optOffset + optHeaderSize + sectionCount * 40 > data.Length)
                {
                    return false;
                }

                // 仅解析 PE32+ (x64) 镜像。
                if (BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(optOffset, 2)) != 0x020B)
                {
                    return false;
                }

                var sizeOfImage = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(optOffset + 56, 4));
                var dirCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(optOffset + 108, 4));
                var excRVA = dirCount > 3 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(optOffset + 112 + 3 * 8, 4)) : 0;
                var excSize = dirCount > 3 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(optOffset + 112 + 3 * 8 + 4, 4)) : 0;

                var sections = new SectionInfo[sectionCount];
                var textRVA = 0;
                var textLen = 0;
                var rdataRVA = 0;
                var rdataLen = 0;
                var secTableOffset = optOffset + optHeaderSize;
                for (var index = 0; index < sectionCount; index++)
                {
                    var off = secTableOffset + index * 40;
                    var nameSpan = data.Slice(off, 8);
                    var vsize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 8, 4));
                    var vaddr = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 12, 4));
                    var rsize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 16, 4));
                    var sectionLimit = Math.Max(vsize, rsize);
                    sections[index] = new(vaddr, sectionLimit);

                    var usableLen = Math.Min(vsize > 0 ? vsize : rsize, Math.Max(0, data.Length - vaddr));
                    if (SectionNameEquals(nameSpan, ".text"u8))
                    {
                        textRVA = vaddr;
                        textLen = usableLen;
                    }
                    else if (SectionNameEquals(nameSpan, ".rdata"u8))
                    {
                        rdataRVA = vaddr;
                        rdataLen = usableLen;
                    }
                }

                if (textRVA <= 0 || textLen <= 0 || rdataRVA <= 0 || rdataLen <= 0)
                {
                    return false;
                }

                var entryCount = excRVA > 0 && excSize >= 12 ? excSize / 12 : 0;
                view = new(
                    data,
                    sections,
                    baseAddress,
                    sizeOfImage,
                    textRVA,
                    textLen,
                    rdataRVA,
                    rdataLen,
                    excRVA,
                    entryCount);
                return true;
            }

            public bool TryGetSpan
            (
                int                    rva,
                int                    length,
                out ReadOnlySpan<byte> span
            )
            {
                span = default;
                if (rva < 0 || length <= 0)
                {
                    return false;
                }

                foreach (var sec in sections)
                {
                    if (rva < sec.VirtualAddress || (long)rva + length > (long)sec.VirtualAddress + sec.VirtualSize)
                    {
                        continue;
                    }

                    if ((long)rva + length > buffer.Length)
                    {
                        return false;
                    }

                    span = buffer.Slice(rva, length);
                    return true;
                }

                return false;
            }

            public ReadOnlySpan<byte> GetTextSpan() =>
                TryGetSpan(TextRVA, TextLength, out var span) ? span : ReadOnlySpan<byte>.Empty;

            public ReadOnlySpan<byte> GetRDataSpan() =>
                TryGetSpan(RDataRVA, RDataLength, out var span) ? span : ReadOnlySpan<byte>.Empty;

            public ReadOnlySpan<byte> GetPDataSpan() =>
                PDataEntryCount > 0 && TryGetSpan(PDataRVA, PDataEntryCount * 12, out var span)
                    ? span
                    : ReadOnlySpan<byte>.Empty;

            private static bool SectionNameEquals
            (
                ReadOnlySpan<byte> rawName,
                ReadOnlySpan<byte> expected
            )
            {
                var length = rawName.IndexOf((byte)0);
                if (length < 0)
                {
                    length = rawName.Length;
                }

                return rawName[..length].SequenceEqual(expected);
            }
        }

        public static ResolvedNativeLayout ResolveForCurrentProcess()
        {
            var module = Process.GetCurrentProcess().MainModule;
            var moduleBase = module?.BaseAddress ?? nint.Zero;
            var moduleSize = module?.ModuleMemorySize ?? 0;

            try
            {
                if (!PEImageView.TryFromMappedMemory(moduleBase, moduleSize, out var pe))
                {
                    return BuildFallbackOnly("pe-header-unavailable");
                }

                var anchors = CaptureRuntimeFFCSAnchors(moduleBase, (int)pe.SizeOfImage);
                var layout = Resolve(in pe, anchors, sig => TryScanFallbackSig(sig, moduleBase, moduleSize));
                if (!layout.IsComplete)
                {
                    DalamudServices.PluginLog.Warning(
                        $"[FrameOptimization] Incomplete native layout: select=0x{layout.UpdateSettingsAddress:X} present=0x{layout.SwapChainPresentAddress:X} range=0x{layout.RangeCallbackAddress:X} create=0x{layout.CreateFeatureAddress:X} eval=0x{layout.EvaluateAddress:X}");
                }

                return layout;
            }
            catch (Exception exception)
            {
                DalamudServices.PluginLog.Error(exception, "[FrameOptimization] NativeLayoutResolver failed; falling back to signature scan.");
                return BuildFallbackOnly(exception.GetType().Name);
            }
        }

        internal static ResolvedNativeLayout? TryResolveFromMappedMemory
        (
            nint           moduleBase,
            int            moduleMemorySize,
            in FFCSAnchors anchors
        ) => PEImageView.TryFromMappedMemory(moduleBase, moduleMemorySize, out var pe)
            ? Resolve(in pe, in anchors)
            : null;

        private static ResolvedNativeLayout Resolve
        (
            in PEImageView    pe,
            in FFCSAnchors    anchors,
            Func<string, int>? fallbackRVAProvider = null
        )
        {
            var updateSettingsRVA = anchors.UpdateSettingsRVA;
            if (updateSettingsRVA <= 0 && fallbackRVAProvider is not null)
            {
                updateSettingsRVA = fallbackRVAProvider(UpdateSettingsFallbackSig.Signature);
            }

            var presentRVA = anchors.SwapChainPresentRVA;
            if (presentRVA <= 0 && fallbackRVAProvider is not null)
            {
                presentRVA = fallbackRVAProvider(SwapChainPresentFallbackSig.Signature);
            }

            // 1. DLSSRangeCallback：优先校验 RTM->RenderSizeCallback，其次扫描 FFCS UpdateSettings 调用者，最后通配签名兜底。
            var effectiveAnchors = anchors with
            {
                UpdateSettingsRVA   = updateSettingsRVA,
                SwapChainPresentRVA = presentRVA
            };
            var rangeRVA = ResolveRangeCallbackRVA(in pe, in effectiveAnchors);
            if (rangeRVA == 0 && fallbackRVAProvider is not null)
            {
                rangeRVA = fallbackRVAProvider(RangeCallbackFallbackSig.Signature);
            }

            // 2. DLSSCreateFeature + DLSSPresetOffset：通过 5 个不可变 NGX Preset 字符串交叉引用 + .pdata 链自动定位。
            var (createRVA, presetOffset) = ResolveCreateFeatureAndPreset(in pe, in effectiveAnchors);
            if (createRVA == 0 && fallbackRVAProvider is not null)
            {
                createRVA = fallbackRVAProvider(CreateFeatureFallbackSig.Signature);
                if (createRVA > 0)
                {
                    presetOffset = ExtractPresetOffsetFromFunction(in pe, createRVA, in effectiveAnchors);
                }
            }

            // 3. DLSSUseRezoScaleOffset：直接从 Dlss::UpdateSettings 函数体解码。
            var useRezoScaleOffset = updateSettingsRVA > 0
                ? ResolveUseRezoScaleOffset(in pe, updateSettingsRVA, in effectiveAnchors)
                : null;

            // 4. DeviceFullscreenOffset：直接从 SwapChain::Present 函数体解码。
            var deviceFullscreenOffset = presentRVA > 0
                ? ResolveDeviceFullscreenOffset(in pe, presentRVA, in effectiveAnchors)
                : null;

            // 5. RTMAppliedHeightOffset / RTMDynamicActiveFlagOffset：通过 FFCS RenderTargetManager 与 GraphicsConfig 锚点解码。
            var rtmAppliedHeightOffset = effectiveAnchors.RTMInstanceRVA > 0
                ? ResolveRTMAppliedHeightOffset(in pe, in effectiveAnchors)
                : null;
            var rtmDynamicActiveFlagOffset = effectiveAnchors.GraphicsConfigInstanceRVA > 0
                ? ResolveRTMDynamicActiveFlagOffset(in pe, in effectiveAnchors)
                : null;

            // 6. DLSSEvaluate + 参数结构字段：通过 NGX Evaluate 字符串 -> 唯一调用者 -> .pdata 链与 FFCS 锚点解码。
            var evalRVA = ResolveEvaluateRVA(in pe);
            if (evalRVA == 0 && fallbackRVAProvider is not null)
            {
                evalRVA = fallbackRVAProvider(EvaluateFallbackSig.Signature);
            }

            int? evalOutTex = null;
            int? evalDLSS = null;
            int? evalRenderDims = null;
            if (evalRVA > 0)
            {
                DecodeEvaluateArgsLayout(
                    in pe,
                    evalRVA,
                    in effectiveAnchors,
                    out evalOutTex,
                    out evalDLSS,
                    out evalRenderDims);
            }

            return new(
                UpdateSettingsAddress: ToAddress(pe.BaseAddress, updateSettingsRVA),
                SwapChainPresentAddress: ToAddress(pe.BaseAddress, presentRVA),
                RangeCallbackAddress: ToAddress(pe.BaseAddress, rangeRVA),
                CreateFeatureAddress: ToAddress(pe.BaseAddress, createRVA),
                EvaluateAddress: ToAddress(pe.BaseAddress, evalRVA),
                DLSSPresetOffset: presetOffset,
                DLSSUseRezoScaleOffset: useRezoScaleOffset,
                RTMAppliedHeightOffset: rtmAppliedHeightOffset,
                RTMDynamicActiveFlagOffset: rtmDynamicActiveFlagOffset,
                DeviceFullscreenOffset: deviceFullscreenOffset,
                EvalOutputTextureOffset: evalOutTex,
                EvalDLSSOffset: evalDLSS,
                EvalRenderDimensionsOffset: evalRenderDims);
        }

        internal static FFCSAnchors CaptureRuntimeFFCSAnchors
        (
            nint moduleBase,
            int  sizeOfImage
        )
        {
            var rtmInstance = RenderTargetManager.Instance();
            var renderSizeCallbackAddr = rtmInstance != null ? (nint)rtmInstance->RenderSizeCallback : nint.Zero;

            // 使用 Marshal.OffsetOf<T> 读取当前宿主 FFXIVClientStructs 的运行时字段偏移：
            // 避免空指针 ldflda 在 .NET 10 JIT 下抛出 NullReferenceException，也不在栈上分配 920 KB 的 Device。
            var dlssApplied = FieldOffset<Dlss>(nameof(Dlss.Applied));

            return new(
                UpdateSettingsRVA: ToRVA(Dlss.Addresses.UpdateSettings.Value, moduleBase, sizeOfImage),
                SwapChainPresentRVA: ToRVA(SwapChain.Addresses.Present.Value, moduleBase, sizeOfImage),
                GraphicsConfigInstanceRVA: ToRVA(GraphicsConfig.Addresses.Instance.Value, moduleBase, sizeOfImage),
                RTMInstanceRVA: ToRVA(RenderTargetManager.Addresses.Instance.Value, moduleBase, sizeOfImage),
                RenderSizeCallbackRVA: ToRVA(renderSizeCallbackAddr, moduleBase, sizeOfImage),
                DLSSStructSize: sizeof(Dlss),
                DLSSRequestedOffset: FieldOffset<Dlss>(nameof(Dlss.Requested)),
                DLSSSettingsSize: sizeof(Dlss.Settings),
                DLSSAppliedOptimalOffset: dlssApplied + FieldOffset<Dlss.Settings>(nameof(Dlss.Settings.OptimalWidth)),
                DLSSAppliedMinOffset: dlssApplied + FieldOffset<Dlss.Settings>(nameof(Dlss.Settings.MinWidth)),
                DLSSAppliedMaxOffset: dlssApplied + FieldOffset<Dlss.Settings>(nameof(Dlss.Settings.MaxWidth)),
                DLSSNGXParametersOffset: FieldOffset<Dlss>(nameof(Dlss.NgxParameters)),
                DLSSNGXFeatureOffset: FieldOffset<Dlss>(nameof(Dlss.NgxFeature)),
                DLSSFlagsOffset: FieldOffset<Dlss>(nameof(Dlss.Flags)),
                GraphicsConfigRezoScaleOffset: FieldOffset<GraphicsConfig>(nameof(GraphicsConfig.GraphicsRezoScale)),
                DeviceFrameRateLimitPresentOffset: FieldOffset<Device>(nameof(Device.FrameRateLimitPresent)),
                DeviceIDOffset: FieldOffset<Device>(nameof(Device.DeviceId)),
                DeviceHWNDOffset: FieldOffset<Device>(nameof(Device.hWnd)),
                RTMRenderHeightOffset: FieldOffset<RenderTargetManager>(nameof(RenderTargetManager.RenderHeight)),
                RTMMaxRenderHeightOffset: FieldOffset<RenderTargetManager>(nameof(RenderTargetManager.MaxRenderHeight)),
                RTMMinRenderHeightOffset: FieldOffset<RenderTargetManager>(nameof(RenderTargetManager.MinRenderHeight)),
                RTMRenderSizeCallbackOffset: FieldOffset<RenderTargetManager>(nameof(RenderTargetManager.RenderSizeCallback)),
                TextureMipRenderTargetsOffset: FieldOffset<Texture>(nameof(Texture.MipRenderTargets)));
        }

        private static int FieldOffset<T>(string fieldName) where T : unmanaged =>
            (int)Marshal.OffsetOf<T>(fieldName);

        private static int TryScanFallbackSig
        (
            string signature,
            nint   moduleBase,
            int    moduleSize
        ) =>
            DalamudServices.SigScanner.TryScanText(signature, out var addr)
                ? ToRVA(addr, moduleBase, moduleSize)
                : 0;

        private static ResolvedNativeLayout BuildFallbackOnly(string reason)
        {
            var updateAddr = TryScanAddress(UpdateSettingsFallbackSig);
            var presentAddr = TryScanAddress(SwapChainPresentFallbackSig);
            var rangeAddr = TryScanAddress(RangeCallbackFallbackSig);
            var createAddr = TryScanAddress(CreateFeatureFallbackSig);
            var evalAddr = TryScanAddress(EvaluateFallbackSig);
            DalamudServices.PluginLog.Warning(
                $"[FrameOptimization] NativeLayout fallback-only ({reason}): select=0x{updateAddr:X} present=0x{presentAddr:X} range=0x{rangeAddr:X} create=0x{createAddr:X} eval=0x{evalAddr:X}");
            return new(
                updateAddr,
                presentAddr,
                rangeAddr,
                createAddr,
                evalAddr,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null);
        }

        private static nint TryScanAddress(CompSig sig) => sig.ScanText();

        private static int ResolveRangeCallbackRVA
        (
            in PEImageView pe,
            in FFCSAnchors anchors
        )
        {
            if (anchors.UpdateSettingsRVA <= 0)
            {
                return 0;
            }

            // 路径 A：如果游戏当前已向 RenderTargetManager 注册 RenderSizeCallback，校验其内部确实调用了 Dlss::UpdateSettings。
            if (anchors.RenderSizeCallbackRVA > 0 &&
                TryGetFullFunctionSpan(in pe, anchors.RenderSizeCallbackRVA, out var cbStart, out var cbBytes) &&
                ContainsRelativeCallTo(cbBytes, cbStart, anchors.UpdateSettingsRVA))
            {
                return cbStart;
            }

            // 路径 B：扫描 .text 中所有调用 FFCS Dlss::UpdateSettings 的函数，筛选出同时引用 GraphicsConfig.Instance
            // 并读取 Applied.Optimal/Min/Max 的唯一回调实现（在未切到 DLSS 时同样可解析）。
            var callers = FindRelativeCallers(in pe, anchors.UpdateSettingsRVA);
            var candidates = new HashSet<int>();
            foreach (var callRVA in callers)
            {
                if (!TryResolvePrimaryFunction(in pe, callRVA, out var funcStart, out _))
                {
                    continue;
                }

                if (!TryGetFullFunctionSpan(in pe, funcStart, out var spanStart, out var fb))
                {
                    continue;
                }

                if (anchors.GraphicsConfigInstanceRVA > 0 &&
                    !ContainsRIPReference(fb, spanStart, 0x8B, anchors.GraphicsConfigInstanceRVA))
                {
                    continue;
                }

                if (ContainsInt32LittleEndian(fb, anchors.DLSSAppliedOptimalOffset) &&
                    ContainsInt32LittleEndian(fb, anchors.DLSSAppliedMinOffset) &&
                    ContainsInt32LittleEndian(fb, anchors.DLSSAppliedMaxOffset))
                {
                    candidates.Add(spanStart);
                }
            }

            return candidates.Count == 1 ? candidates.First() : 0;
        }

        private static (int CreateRVA, int? PresetOffset) ResolveCreateFeatureAndPreset
        (
            in PEImageView pe,
            in FFCSAnchors anchors
        )
        {
            var allPresetStrRVAs = new HashSet<int>();
            foreach (var strBytes in NGXPresetStrings)
            {
                foreach (var rva in FindRDataStrings(in pe, strBytes))
                {
                    allPresetStrRVAs.Add(rva);
                }
            }

            if (allPresetStrRVAs.Count == 0)
            {
                return (0, null);
            }

            var perFuncHits = new Dictionary<int, List<int>>();
            foreach (var leaRVA in FindRIPReferencesToSet(in pe, 0x8D, allPresetStrRVAs))
            {
                if (!TryResolvePrimaryFunction(in pe, leaRVA, out var funcStart, out _))
                {
                    continue;
                }

                if (!perFuncHits.TryGetValue(funcStart, out var list))
                {
                    list                   = [];
                    perFuncHits[funcStart] = list;
                }

                list.Add(leaRVA);
            }

            var matched = new List<(int FuncStart, int? PresetOffset)>();
            foreach (var (funcStart, leaList) in perFuncHits)
            {
                if (leaList.Count < 3)
                {
                    continue;
                }

                if (!TryGetFullFunctionSpan(in pe, funcStart, out var spanStart, out var fb))
                {
                    continue;
                }

                if (anchors.DLSSNGXParametersOffset > 0 &&
                    !ContainsInt32LittleEndian(fb, anchors.DLSSNGXParametersOffset))
                {
                    continue;
                }

                var presetOffset = ExtractPresetOffsetNearLEAs(fb, spanStart, leaList, in anchors);
                matched.Add((spanStart, presetOffset));
            }

            return matched.Count == 1 ? matched[0] : (0, null);
        }

        private static int? ExtractPresetOffsetFromFunction
        (
            in PEImageView pe,
            int            funcStartRVA,
            in FFCSAnchors anchors
        )
        {
            if (!TryGetFullFunctionSpan(in pe, funcStartRVA, out var spanStart, out var fb))
            {
                return null;
            }

            var strRVAs = new HashSet<int>();
            foreach (var strBytes in NGXPresetStrings)
            {
                foreach (var rva in FindRDataStrings(in pe, strBytes))
                {
                    strRVAs.Add(rva);
                }
            }

            if (strRVAs.Count == 0)
            {
                return null;
            }

            var leaList = new List<int>();
            for (var index = 1; index < fb.Length - 6; index++)
            {
                if (fb[index] != 0x8D)
                {
                    continue;
                }

                var rex = fb[index - 1];
                if (rex is not (0x48 or 0x4C) || (fb[index + 1] & 0xC7) != 0x05)
                {
                    continue;
                }

                var disp = BinaryPrimitives.ReadInt32LittleEndian(fb.Slice(index + 2, 4));
                var target = spanStart + (index - 1) + 7 + disp;
                if (strRVAs.Contains(target))
                {
                    leaList.Add(spanStart + index - 1);
                }
            }

            return leaList.Count >= 3 ? ExtractPresetOffsetNearLEAs(fb, spanStart, leaList, in anchors) : null;
        }

        private static int? ExtractPresetOffsetNearLEAs
        (
            ReadOnlySpan<byte> fb,
            int                funcStartRVA,
            List<int>          leaRVAs,
            in FFCSAnchors     anchors
        )
        {
            var minOff = anchors.DLSSRequestedOffset;
            var maxOff = anchors.DLSSRequestedOffset + anchors.DLSSSettingsSize;
            var votes = new Dictionary<int, int>();

            foreach (var leaRVA in leaRVAs)
            {
                var rel = leaRVA - funcStartRVA;
                var lo = Math.Max(0, rel - 24);
                var hi = Math.Min(fb.Length - 4, rel + 64);

                for (var index = lo; index < hi; index++)
                {
                    // 匹配 mov r8d, [baseReg + disp]（Windows x64 第 3 参数 r8d，对应 NVSDK_NGX_Parameter_SetUI 的值）。
                    var rex = fb[index];
                    if ((rex & 0xF4) != 0x44 || (rex & 0x08) != 0)
                    {
                        continue;
                    }

                    if (index + 2 >= fb.Length || fb[index + 1] != 0x8B)
                    {
                        continue;
                    }

                    if (!TryDecodeModRM(fb, index + 2, rex, out var reg, out _, out var disp, out _))
                    {
                        continue;
                    }

                    if (reg == 8 && disp >= minOff && disp + 4 <= maxOff && (disp & 3) == 0)
                    {
                        votes[disp] = votes.TryGetValue(disp, out var count) ? count + 1 : 1;
                        break;
                    }
                }
            }

            if (votes.Count == 1)
            {
                var pair = votes.First();
                if (pair.Value >= 3)
                {
                    return pair.Key;
                }
            }

            return null;
        }

        private static int? ResolveUseRezoScaleOffset
        (
            in PEImageView pe,
            int            updateSettingsRVA,
            in FFCSAnchors anchors
        )
        {
            if (!TryGetFullFunctionSpan(in pe, updateSettingsRVA, out _, out var fb))
            {
                return null;
            }

            var minOff = anchors.DLSSNGXFeatureOffset + 8;
            var maxOff = anchors.DLSSStructSize;
            var candidates = new HashSet<int>();

            for (var index = 0; index < fb.Length - 5; index++)
            {
                // 匹配 [REX]? 0F B6 modrm disp（movzx r32, byte ptr [reg + disp]）
                if (fb[index] == 0x0F && fb[index + 1] == 0xB6)
                {
                    var rex = index > 0 && (fb[index - 1] & 0xF0) == 0x40 ? fb[index - 1] : (byte)0;
                    if (TryDecodeModRM(fb, index + 2, rex, out _, out _, out var disp, out _) &&
                        disp >= minOff && disp < maxOff && disp != anchors.DLSSFlagsOffset)
                    {
                        candidates.Add(disp);
                    }
                }
                // 兼容编译器直接生成 cmp byte ptr [reg + disp], 0/1（[REX]? 80 /7 disp imm8）
                else if (fb[index] == 0x80 && (fb[index + 1] & 0x38) == 0x38)
                {
                    var rex = index > 0 && (fb[index - 1] & 0xF0) == 0x40 ? fb[index - 1] : (byte)0;
                    if (TryDecodeModRM(fb, index + 1, rex, out _, out _, out var disp, out var nextOff) &&
                        nextOff < fb.Length && fb[nextOff] is 0 or 1 &&
                        disp >= minOff && disp < maxOff && disp != anchors.DLSSFlagsOffset)
                    {
                        candidates.Add(disp);
                    }
                }
            }

            return candidates.Count == 1 ? candidates.First() : null;
        }

        private static int? ResolveDeviceFullscreenOffset
        (
            in PEImageView pe,
            int            swapChainPresentRVA,
            in FFCSAnchors anchors
        )
        {
            if (!TryGetFullFunctionSpan(in pe, swapChainPresentRVA, out _, out var fb))
            {
                return null;
            }

            var minOff = anchors.DeviceIDOffset + 4;
            var maxOff = anchors.DeviceHWNDOffset;
            if (minOff >= maxOff)
            {
                return null;
            }

            // 在 SwapChain::Present 内锚定 Device.FrameRateLimitPresent 的 word 读取，并记录持有 Device* 的基址寄存器。
            var candidates = new HashSet<int>();
            for (var index = 0; index < fb.Length - 6; index++)
            {
                if (fb[index] != 0x0F || fb[index + 1] != 0xB7)
                {
                    continue;
                }

                var rex = index > 0 && (fb[index - 1] & 0xF0) == 0x40 ? fb[index - 1] : (byte)0;
                if (!TryDecodeModRM(fb, index + 2, rex, out _, out var deviceBaseReg, out var limitDisp, out var afterAnchor) ||
                    limitDisp != anchors.DeviceFrameRateLimitPresentOffset)
                {
                    continue;
                }

                var windowEnd = Math.Min(fb.Length - 5, afterAnchor + 64);
                for (var cursor = afterAnchor; cursor < windowEnd; cursor++)
                {
                    // 匹配 cmp byte [dev+disp], r8 (38/3A) | cmp byte [dev+disp], 0 (80 /7) | movzx r32, byte [dev+disp] (0F B6)
                    if (fb[cursor] is 0x38 or 0x3A or 0x80)
                    {
                        if (fb[cursor] == 0x80 && (fb[cursor + 1] & 0x38) != 0x38)
                        {
                            continue;
                        }

                        var cmpRex = cursor > 0 && (fb[cursor - 1] & 0xF0) == 0x40 ? fb[cursor - 1] : (byte)0;
                        if (TryDecodeModRM(fb, cursor + 1, cmpRex, out _, out var baseReg, out var disp, out _) &&
                            baseReg == deviceBaseReg && disp >= minOff && disp < maxOff)
                        {
                            candidates.Add(disp);
                        }
                    }
                    else if (fb[cursor] == 0x0F && fb[cursor + 1] == 0xB6)
                    {
                        var movRex = cursor > 0 && (fb[cursor - 1] & 0xF0) == 0x40 ? fb[cursor - 1] : (byte)0;
                        if (TryDecodeModRM(fb, cursor + 2, movRex, out _, out var baseReg, out var disp, out _) &&
                            baseReg == deviceBaseReg && disp >= minOff && disp < maxOff)
                        {
                            candidates.Add(disp);
                        }
                    }
                }
            }

            return candidates.Count == 1 ? candidates.First() : null;
        }

        private static int? ResolveRTMAppliedHeightOffset
        (
            in PEImageView pe,
            in FFCSAnchors anchors
        )
        {
            var rtmTargetSet = new HashSet<int> { anchors.RTMInstanceRVA };
            var refs = FindRIPReferencesToSet(in pe, 0x8B, rtmTargetSet);
            var visitedFuncs = new HashSet<int>();
            var candidates = new HashSet<int>();

            var minOff = Math.Max(0, anchors.RTMRenderHeightOffset - 16);
            var maxOff = anchors.RTMRenderHeightOffset;

            foreach (var movRVA in refs)
            {
                if (!TryResolvePrimaryFunction(in pe, movRVA, out var funcStart, out _) ||
                    !visitedFuncs.Add(funcStart))
                {
                    continue;
                }

                if (!TryGetFullFunctionSpan(in pe, funcStart, out _, out var fb))
                {
                    continue;
                }

                for (var index = 0; index < fb.Length - 8; index++)
                {
                    if (fb[index] != 0x0F || fb[index + 1] != 0xB7)
                    {
                        continue;
                    }

                    var rex = index > 0 && (fb[index - 1] & 0xF0) == 0x40 ? fb[index - 1] : (byte)0;
                    if (!TryDecodeModRM(fb, index + 2, rex, out _, out var rtmBaseReg, out var maxHDisp, out var afterLoad) ||
                        maxHDisp != anchors.RTMMaxRenderHeightOffset)
                    {
                        continue;
                    }

                    // 紧随 MaxRenderHeight 读取后的 16 位比较：66 [REX]? (39|3B) [rtmBaseReg + appliedHDisp]
                    var windowEnd = Math.Min(fb.Length - 6, afterLoad + 24);
                    for (var cursor = afterLoad; cursor < windowEnd; cursor++)
                    {
                        if (fb[cursor] != 0x66)
                        {
                            continue;
                        }

                        var opIdx = cursor + 1;
                        byte cmpRex = 0;
                        if (opIdx < fb.Length && (fb[opIdx] & 0xF0) == 0x40)
                        {
                            cmpRex = fb[opIdx++];
                        }

                        if (opIdx + 2 >= fb.Length || fb[opIdx] is not (0x39 or 0x3B))
                        {
                            continue;
                        }

                        if (TryDecodeModRM(fb, opIdx + 1, cmpRex, out _, out var baseReg, out var disp, out _) &&
                            baseReg == rtmBaseReg && disp >= minOff && disp < maxOff && (disp & 1) == 0)
                        {
                            candidates.Add(disp);
                            break;
                        }
                    }
                }
            }

            return candidates.Count == 1 ? candidates.First() : null;
        }

        private static int? ResolveRTMDynamicActiveFlagOffset
        (
            in PEImageView pe,
            in FFCSAnchors anchors
        )
        {
            if (anchors.GraphicsConfigInstanceRVA <= 0 ||
                anchors.RTMRenderSizeCallbackOffset <= 0 ||
                anchors.RTMMaxRenderHeightOffset <= 0 ||
                anchors.RTMMinRenderHeightOffset <= 0)
            {
                return null;
            }

            var gcTargetSet = new HashSet<int> { anchors.GraphicsConfigInstanceRVA };
            var refs = FindRIPReferencesToSet(in pe, 0x8B, gcTargetSet);
            var visitedFuncs = new HashSet<int>();
            var candidates = new HashSet<int>();

            var minOff = anchors.RTMMinRenderHeightOffset + 2;
            var maxOff = anchors.RTMMinRenderHeightOffset + 16;

            foreach (var movRVA in refs)
            {
                if (!TryResolvePrimaryFunction(in pe, movRVA, out var funcStart, out _) ||
                    !visitedFuncs.Add(funcStart))
                {
                    continue;
                }

                if (!TryGetFullFunctionSpan(in pe, funcStart, out _, out var fb))
                {
                    continue;
                }

                if (!ContainsInt32LittleEndian(fb, anchors.RTMRenderSizeCallbackOffset) ||
                    !ContainsInt32LittleEndian(fb, anchors.RTMMaxRenderHeightOffset) ||
                    !ContainsInt32LittleEndian(fb, anchors.RTMMinRenderHeightOffset))
                {
                    continue;
                }

                var rtmBaseRegs = new HashSet<int>();
                for (var index = 0; index < fb.Length - 6; index++)
                {
                    if (fb[index] != 0x0F || fb[index + 1] != 0xB7)
                    {
                        continue;
                    }

                    var rex = index > 0 && (fb[index - 1] & 0xF0) == 0x40 ? fb[index - 1] : (byte)0;
                    if (TryDecodeModRM(fb, index + 2, rex, out _, out var baseReg, out var disp, out _) &&
                        disp == anchors.RTMMaxRenderHeightOffset)
                    {
                        rtmBaseRegs.Add(baseReg);
                    }
                }

                if (rtmBaseRegs.Count == 0)
                {
                    continue;
                }

                // 在 GetRenderSize 中同时对同一 RTM 字节标记执行置 1（热路径）与清 0（重置路径）：[REX]? C6 /0 disp imm8。
                var flagWriteMasks = new Dictionary<int, int>();
                for (var index = 0; index < fb.Length - 6; index++)
                {
                    if (fb[index] != 0xC6 || (fb[index + 1] & 0x38) != 0)
                    {
                        continue;
                    }

                    var rex = index > 0 && (fb[index - 1] & 0xF0) == 0x40 ? fb[index - 1] : (byte)0;
                    if (!TryDecodeModRM(fb, index + 1, rex, out _, out var baseReg, out var disp, out var nextOff) ||
                        nextOff >= fb.Length ||
                        !rtmBaseRegs.Contains(baseReg) ||
                        disp < minOff ||
                        disp > maxOff)
                    {
                        continue;
                    }

                    var imm = fb[nextOff];
                    if (imm is 0 or 1)
                    {
                        var bit = imm == 0 ? 1 : 2;
                        flagWriteMasks[disp] = flagWriteMasks.TryGetValue(disp, out var mask) ? mask | bit : bit;
                    }
                }

                foreach (var (disp, mask) in flagWriteMasks)
                {
                    if (mask == 3)
                    {
                        candidates.Add(disp);
                    }
                }
            }

            return candidates.Count == 1 ? candidates.First() : null;
        }

        private static int ResolveEvaluateRVA(in PEImageView pe)
        {
            var biasMaskRVAs = FindRDataStrings(in pe, NGXBiasMaskString);
            if (biasMaskRVAs.Count == 0)
            {
                return 0;
            }

            var jitterXRVAs = FindRDataStrings(in pe, NGXJitterXString);
            var ngxEvalFuncs = new HashSet<int>();
            foreach (var leaRVA in FindRIPReferencesToSet(in pe, 0x8D, biasMaskRVAs))
            {
                if (!TryResolvePrimaryFunction(in pe, leaRVA, out var ngxStart, out _))
                {
                    continue;
                }

                if (jitterXRVAs.Count > 0 &&
                    TryGetFullFunctionSpan(in pe, ngxStart, out var spanStart, out var fb) &&
                    !ContainsAnyRIPReference(fb, spanStart, 0x8D, jitterXRVAs))
                {
                    continue;
                }

                ngxEvalFuncs.Add(ngxStart);
            }

            var callers = new HashSet<int>();
            foreach (var ngxFunc in ngxEvalFuncs)
            {
                foreach (var callRVA in FindRelativeCallers(in pe, ngxFunc))
                {
                    if (TryResolvePrimaryFunction(in pe, callRVA, out var callerStart, out _))
                    {
                        callers.Add(callerStart);
                    }
                }
            }

            return callers.Count == 1 ? callers.First() : 0;
        }

        private static void DecodeEvaluateArgsLayout
        (
            in PEImageView pe,
            int            evalRVA,
            in FFCSAnchors anchors,
            out int?       outputTextureOffset,
            out int?       dlssOffset,
            out int?       renderDimensionsOffset
        )
        {
            outputTextureOffset    = null;
            dlssOffset             = null;
            renderDimensionsOffset = null;

            if (!TryGetFullFunctionSpan(in pe, evalRVA, out _, out var fb))
            {
                return;
            }

            var argReg = FindSavedFirstArgRegister(fb);
            if (argReg < 0)
            {
                return;
            }

            var qwordLoads = new List<(int Pos, int DstReg, int Disp)>();
            var resetCandidates = new HashSet<int>();

            for (var index = 0; index < fb.Length - 4; index++)
            {
                // 收集 64 位字段读取：mov r64, [argReg + disp]（REX.W=1, opcode=0x8B）
                var rex = fb[index];
                if ((rex & 0xF8) == 0x48 && fb[index + 1] == 0x8B &&
                    TryDecodeModRM(fb, index + 2, rex, out var dstReg, out var baseReg, out var disp, out var nextOff) &&
                    baseReg == argReg && disp is >= 0 and <= 0x200)
                {
                    qwordLoads.Add((index, dstReg, disp));

                    // 锚点 1：OutputTexture 紧接着读取 [dstReg + Texture.MipRenderTargets]
                    if (!outputTextureOffset.HasValue &&
                        HasSubsequentFieldLoad(fb, nextOff, Math.Min(fb.Length, nextOff + 16), dstReg, anchors.TextureMipRenderTargetsOffset))
                    {
                        outputTextureOffset = disp;
                    }

                    // 锚点 2：DLSS 指针随后读取 [dstReg + Dlss.NgxParameters] 与 [dstReg + Dlss.NgxFeature]
                    if (!dlssOffset.HasValue &&
                        HasSubsequentFieldLoad(fb, nextOff, Math.Min(fb.Length, nextOff + 80), dstReg, anchors.DLSSNGXParametersOffset) &&
                        HasSubsequentFieldLoad(fb, nextOff, Math.Min(fb.Length, nextOff + 80), dstReg, anchors.DLSSNGXFeatureOffset))
                    {
                        dlssOffset = disp;
                    }
                }

                // 锚点 3：ResetHistory 是整个函数中对 argReg 唯一的字节零扩展读取（[REX]? 0F B6 [argReg + disp]）
                if (fb[index] == 0x0F && fb[index + 1] == 0xB6)
                {
                    var byteRex = index > 0 && (fb[index - 1] & 0xF0) == 0x40 ? fb[index - 1] : (byte)0;
                    if (TryDecodeModRM(fb, index + 2, byteRex, out _, out var byteBaseReg, out var byteDisp, out _) &&
                        byteBaseReg == argReg && byteDisp is >= 0 and <= 0x200)
                    {
                        resetCandidates.Add(byteDisp);
                    }
                }
            }

            var resetHistoryOffset = resetCandidates.Count == 1 ? (int?)resetCandidates.First() : null;

            // 锚点 4：RenderWidth/RenderHeight 位于 DLSS 指针之后、紧贴 ResetHistory 之前的 64 位字段（或最后一次单次栈写出的 64 位字段）。
            var resolvedDLSSOffset = dlssOffset;
            if (resetHistoryOffset is { } rst)
            {
                var expectedDim = rst - 8;
                foreach (var load in qwordLoads)
                {
                    if (load.Disp == expectedDim && (!resolvedDLSSOffset.HasValue || load.Disp > resolvedDLSSOffset.Value))
                    {
                        renderDimensionsOffset = expectedDim;
                        break;
                    }
                }
            }

            if (!renderDimensionsOffset.HasValue && dlssOffset is { } dlssOff)
            {
                var tailLoads = qwordLoads
                    .Where(load => load.Disp > dlssOff)
                    .Select(load => load.Disp)
                    .Distinct()
                    .OrderBy(d => d)
                    .ToList();
                if (tailLoads.Count >= 2)
                {
                    renderDimensionsOffset = tailLoads[^1];
                }
            }
        }

        private static int FindSavedFirstArgRegister(ReadOnlySpan<byte> fb)
        {
            // 在前 64 字节中寻找 mov nonVolatileReg, rcx（REX.W=1, opcode=0x8B, mod=11, rm=1 (rcx)）。
            var limit = Math.Min(64, fb.Length - 3);
            for (var index = 0; index < limit; index++)
            {
                var rex = fb[index];
                if (rex is not (0x48 or 0x4C) || fb[index + 1] != 0x8B)
                {
                    continue;
                }

                var modrm = fb[index + 2];
                if ((modrm & 0xC7) != 0xC1)
                {
                    continue;
                }

                var dstReg = ((modrm >> 3) & 7) | ((rex & 4) != 0 ? 8 : 0);
                if (dstReg is 3 or 5 or 6 or 7 or 12 or 13 or 14 or 15)
                {
                    return dstReg;
                }
            }

            return -1;
        }

        private static bool HasSubsequentFieldLoad
        (
            ReadOnlySpan<byte> fb,
            int                start,
            int                end,
            int                expectedBaseReg,
            int                expectedDisp
        )
        {
            if (expectedDisp <= 0)
            {
                return false;
            }

            for (var index = start; index < end - 3; index++)
            {
                var rex = fb[index];
                if ((rex & 0xF8) != 0x48 || fb[index + 1] != 0x8B)
                {
                    continue;
                }

                if (TryDecodeModRM(fb, index + 2, rex, out _, out var baseReg, out var disp, out _) &&
                    baseReg == expectedBaseReg && disp == expectedDisp)
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool TryDecodeModRM
        (
            ReadOnlySpan<byte> code,
            int                modrmIndex,
            byte               rex,
            out int            regField,
            out int            baseReg,
            out int            disp,
            out int            nextOffset
        )
        {
            regField   = 0;
            baseReg    = 0;
            disp       = 0;
            nextOffset = modrmIndex;

            if (modrmIndex < 0 || modrmIndex >= code.Length)
            {
                return false;
            }

            var modrm = code[modrmIndex];
            var mod = (modrm >> 6) & 3;
            if (mod == 3)
            {
                return false;
            }

            regField = ((modrm >> 3) & 7) | ((rex & 4) != 0 ? 8 : 0);
            var rmLow = modrm & 7;
            var cursor = modrmIndex + 1;

            if (rmLow == 4)
            {
                if (cursor >= code.Length)
                {
                    return false;
                }

                var sib = code[cursor++];
                var indexReg = ((sib >> 3) & 7) | ((rex & 2) != 0 ? 8 : 0);
                var baseLow = sib & 7;
                if (indexReg != 4 || mod == 0 && baseLow == 5)
                {
                    return false;
                }

                baseReg = baseLow | ((rex & 1) != 0 ? 8 : 0);
            }
            else if (mod == 0 && rmLow == 5)
            {
                return false;
            }
            else
            {
                baseReg = rmLow | ((rex & 1) != 0 ? 8 : 0);
            }

            switch (mod)
            {
                case 0:
                    disp = 0;
                    break;
                case 1:
                    if (cursor >= code.Length)
                    {
                        return false;
                    }

                    disp = (sbyte)code[cursor++];
                    break;
                case 2:
                    if (cursor + 4 > code.Length)
                    {
                        return false;
                    }

                    disp    = BinaryPrimitives.ReadInt32LittleEndian(code.Slice(cursor, 4));
                    cursor += 4;
                    break;
            }

            nextOffset = cursor;
            return true;
        }

        private static bool TryResolvePrimaryFunction
        (
            in PEImageView pe,
            int            rva,
            out int        beginRVA,
            out int        endRVA
        )
        {
            beginRVA = 0;
            endRVA   = 0;

            var pdata = pe.GetPDataSpan();
            var count = pe.PDataEntryCount;
            if (pdata.IsEmpty || count <= 0)
            {
                return false;
            }

            var lo = 0;
            var hi = count - 1;
            var foundIdx = -1;
            while (lo <= hi)
            {
                var mid = lo + ((hi - lo) >> 1);
                var b = (int)BinaryPrimitives.ReadUInt32LittleEndian(pdata.Slice(mid * 12, 4));
                if (b <= rva)
                {
                    foundIdx = mid;
                    lo       = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            if (foundIdx < 0)
            {
                return false;
            }

            var curBegin = (int)BinaryPrimitives.ReadUInt32LittleEndian(pdata.Slice(foundIdx * 12, 4));
            var curEnd = (int)BinaryPrimitives.ReadUInt32LittleEndian(pdata.Slice(foundIdx * 12 + 4, 4));
            var curUnwind = (int)BinaryPrimitives.ReadUInt32LittleEndian(pdata.Slice(foundIdx * 12 + 8, 4));
            if (rva < curBegin || rva >= curEnd)
            {
                return false;
            }

            // 沿 x64 UNW_FLAG_CHAININFO 链回溯 MSVC 缩包分块函数，确保落点始终是主函数入口而非冷分支块。
            for (var hop = 0; hop < 16; hop++)
            {
                if (!pe.TryGetSpan(curUnwind, 4, out var uwHeader))
                {
                    break;
                }

                var flags = uwHeader[0] >> 3;
                if ((flags & 4) == 0)
                {
                    break;
                }

                var alignedCodes = (uwHeader[2] + 1) & ~1;
                var chainedRVA = curUnwind + 4 + alignedCodes * 2;
                if (!pe.TryGetSpan(chainedRVA, 12, out var chainedEntry))
                {
                    break;
                }

                curBegin  = (int)BinaryPrimitives.ReadUInt32LittleEndian(chainedEntry.Slice(0, 4));
                curEnd    = (int)BinaryPrimitives.ReadUInt32LittleEndian(chainedEntry.Slice(4, 4));
                curUnwind = (int)BinaryPrimitives.ReadUInt32LittleEndian(chainedEntry.Slice(8, 4));
            }

            beginRVA = curBegin;
            endRVA   = curEnd;
            return curBegin > 0 && curEnd > curBegin;
        }

        private static bool TryGetFullFunctionSpan
        (
            in PEImageView         pe,
            int                    primaryBeginRVA,
            out int                funcStartRVA,
            out ReadOnlySpan<byte> bytes
        )
        {
            funcStartRVA = 0;
            bytes        = default;

            if (TryResolvePrimaryFunction(in pe, primaryBeginRVA, out var normalizedStart, out _))
            {
                primaryBeginRVA = normalizedStart;
            }

            var pdata = pe.GetPDataSpan();
            var count = pe.PDataEntryCount;
            if (pdata.IsEmpty || count <= 0)
            {
                return false;
            }

            var lo = 0;
            var hi = count - 1;
            var idx = -1;
            while (lo <= hi)
            {
                var mid = lo + ((hi - lo) >> 1);
                var b = (int)BinaryPrimitives.ReadUInt32LittleEndian(pdata.Slice(mid * 12, 4));
                if (b == primaryBeginRVA)
                {
                    idx = mid;
                    break;
                }

                if (b < primaryBeginRVA)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            if (idx < 0)
            {
                return false;
            }

            var maxEnd = (int)BinaryPrimitives.ReadUInt32LittleEndian(pdata.Slice(idx * 12 + 4, 4));
            var limit = Math.Min(count, idx + 32);
            for (var next = idx + 1; next < limit; next++)
            {
                var nextBegin = (int)BinaryPrimitives.ReadUInt32LittleEndian(pdata.Slice(next * 12, 4));
                if (nextBegin > maxEnd + 0x100)
                {
                    break;
                }

                if (TryResolvePrimaryFunction(in pe, nextBegin, out var resolvedPrimary, out _) &&
                    resolvedPrimary == primaryBeginRVA)
                {
                    var nextEnd = (int)BinaryPrimitives.ReadUInt32LittleEndian(pdata.Slice(next * 12 + 4, 4));
                    if (nextEnd > maxEnd)
                    {
                        maxEnd = nextEnd;
                    }
                }
            }

            var length = Math.Clamp(maxEnd - primaryBeginRVA, 0, MAX_FUNCTION_BYTES);
            if (length <= 0 || !pe.TryGetSpan(primaryBeginRVA, length, out bytes))
            {
                return false;
            }

            funcStartRVA = primaryBeginRVA;
            return true;
        }

        private static HashSet<int> FindRDataStrings
        (
            in PEImageView     pe,
            ReadOnlySpan<byte> needle
        )
        {
            var result = new HashSet<int>();
            var rdata = pe.GetRDataSpan();
            if (rdata.IsEmpty || needle.IsEmpty)
            {
                return result;
            }

            var offset = 0;
            while (offset <= rdata.Length - needle.Length)
            {
                var found = rdata[offset..].IndexOf(needle);
                if (found < 0)
                {
                    break;
                }

                result.Add(pe.RDataRVA + offset + found);
                offset += found + 1;
            }

            return result;
        }

        private static List<int> FindRIPReferencesToSet
        (
            in PEImageView pe,
            byte           opcode,
            HashSet<int>   targetRVAs
        )
        {
            var hits = new List<int>();
            var text = pe.GetTextSpan();
            if (text.IsEmpty || targetRVAs.Count == 0)
            {
                return hits;
            }

            var pos = 1;
            while (pos < text.Length - 6)
            {
                var rel = text[pos..].IndexOf(opcode);
                if (rel < 0)
                {
                    break;
                }

                var idx = pos + rel;
                if (idx >= text.Length - 5)
                {
                    break;
                }

                var rex = text[idx - 1];
                if (rex is (0x48 or 0x4C) && (text[idx + 1] & 0xC7) == 0x05)
                {
                    var disp = BinaryPrimitives.ReadInt32LittleEndian(text.Slice(idx + 2, 4));
                    var insRVA = pe.TextRVA + idx - 1;
                    if (targetRVAs.Contains(insRVA + 7 + disp))
                    {
                        hits.Add(insRVA);
                    }
                }

                pos = idx + 1;
            }

            return hits;
        }

        private static List<int> FindRelativeCallers
        (
            in PEImageView pe,
            int            targetRVA
        )
        {
            var hits = new List<int>();
            var text = pe.GetTextSpan();
            if (text.IsEmpty || targetRVA <= 0)
            {
                return hits;
            }

            var pos = 0;
            while (pos < text.Length - 5)
            {
                var rel = text[pos..].IndexOf((byte)0xE8);
                if (rel < 0)
                {
                    break;
                }

                var idx = pos + rel;
                if (idx + 5 > text.Length)
                {
                    break;
                }

                var disp = BinaryPrimitives.ReadInt32LittleEndian(text.Slice(idx + 1, 4));
                var insRVA = pe.TextRVA + idx;
                if (insRVA + 5 + disp == targetRVA)
                {
                    hits.Add(insRVA);
                }

                pos = idx + 1;
            }

            return hits;
        }

        private static bool ContainsRelativeCallTo
        (
            ReadOnlySpan<byte> fb,
            int                funcStartRVA,
            int                targetRVA
        )
        {
            for (var index = 0; index <= fb.Length - 5; index++)
            {
                if (fb[index] != 0xE8)
                {
                    continue;
                }

                var disp = BinaryPrimitives.ReadInt32LittleEndian(fb.Slice(index + 1, 4));
                if (funcStartRVA + index + 5 + disp == targetRVA)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsRIPReference
        (
            ReadOnlySpan<byte> fb,
            int                funcStartRVA,
            byte               opcode,
            int                targetRVA
        )
        {
            for (var index = 1; index < fb.Length - 5; index++)
            {
                if (fb[index] != opcode)
                {
                    continue;
                }

                if (fb[index - 1] is not (0x48 or 0x4C) || (fb[index + 1] & 0xC7) != 0x05)
                {
                    continue;
                }

                var disp = BinaryPrimitives.ReadInt32LittleEndian(fb.Slice(index + 2, 4));
                if (funcStartRVA + (index - 1) + 7 + disp == targetRVA)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsAnyRIPReference
        (
            ReadOnlySpan<byte> fb,
            int                funcStartRVA,
            byte               opcode,
            HashSet<int>       targetRVAs
        )
        {
            for (var index = 1; index < fb.Length - 5; index++)
            {
                if (fb[index] != opcode)
                {
                    continue;
                }

                if (fb[index - 1] is not (0x48 or 0x4C) || (fb[index + 1] & 0xC7) != 0x05)
                {
                    continue;
                }

                var disp = BinaryPrimitives.ReadInt32LittleEndian(fb.Slice(index + 2, 4));
                if (targetRVAs.Contains(funcStartRVA + (index - 1) + 7 + disp))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsInt32LittleEndian
        (
            ReadOnlySpan<byte> fb,
            int                value
        )
        {
            Span<byte> needle = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(needle, value);
            return fb.IndexOf(needle) >= 0;
        }

        private static int ToRVA
        (
            nint address,
            nint moduleBase,
            int  sizeOfImage
        )
        {
            if (address == nint.Zero || moduleBase == nint.Zero || sizeOfImage <= 0)
            {
                return 0;
            }

            var diff = address - moduleBase;
            return diff > 0 && diff < sizeOfImage ? (int)diff : 0;
        }

        private static nint ToAddress
        (
            nint moduleBase,
            int  rva
        ) => rva > 0 && moduleBase != nint.Zero ? moduleBase + rva : nint.Zero;
    }
}
