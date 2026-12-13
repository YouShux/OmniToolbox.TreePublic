using System.Diagnostics;
using OmenTools;
using OmenTools.Interop.Game.Models;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class HighResolutionUI
{
    // UI 绘制状态设置函数（CN 7.x 0x140638740），支持通配指令解码 + PE .data 唯一指纹双层自动定位 16 槽 UI 采样器表。
    private static readonly CompSig UIDrawSetupSignature = new(
        "48 8B 41 ?? 44 8B DA 4C 8B D1 44 88 88 ?? ?? ?? ?? 39 51 ??",
        "48 8B 41 08 44 8B DA 4C 8B D1 44 88 88 F0 00 00 00 39 51 18");

    // 原版 16 槽 UI 采样器表前 13 项在 .data 段全局唯一（CN 7.x 0x1428AD618），用于代码特征失效时零特征码兜底。
    private static readonly uint[] VanillaUISamplerTableFingerprint =
    [
        0x00000240U, 0x000F8240U, 0x000F826AU, 0x00000240U,
        0x00000255U, 0x000F8255U, 0x0000026AU, 0x000F826AU,
        0x00000242U, 0x00000248U, 0x000F8242U, 0x00008248U,
        0x0000002AU
    ];

    private const int  UI_SAMPLER_TABLE_COUNT        = 16;
    private const uint UI_SAMPLER_FILTER_MASK        = 0x000003C0U;
    private const uint UI_SAMPLER_FILTER_LINEAR_0LOD = 0x00000240U;
    private const uint UI_SAMPLER_FILTER_ANISOTROPIC = 0x000003C0U;
    private const uint UI_SAMPLER_LOD_BIAS_MASK      = 0x000FFC00U;
    private const int  UI_SAMPLER_LOD_BIAS_SHIFT     = 10;
    private const uint UI_SAMPLER_ANISO_MASK         = 0x07000000U;
    private const uint UI_SAMPLER_ANISO_16X          = 0x07000000U;

    private uint*   uiSamplerTable;
    private uint[]? savedUISamplers;
    private bool    uiSamplersPatched;

    private void StartSamplerCrisp()
    {
        if (!EnsureUISamplerTableResolved())
        {
            return;
        }

        for (var index = 0; index < UI_SAMPLER_TABLE_COUNT; index++)
        {
            uiSamplerTable[index] = BuildAnisotropicUISamplerDescriptor(savedUISamplers![index]);
        }

        uiSamplersPatched = true;
    }

    private void StopSamplerCrisp() => RestoreUISamplers();

    private void RestoreUISamplers()
    {
        if (!uiSamplersPatched || uiSamplerTable == null || savedUISamplers is null)
        {
            uiSamplersPatched = false;
            return;
        }

        for (var index = 0; index < UI_SAMPLER_TABLE_COUNT; index++)
        {
            uiSamplerTable[index] = savedUISamplers[index];
        }

        uiSamplersPatched = false;
    }

    private bool EnsureUISamplerTableResolved()
    {
        if (uiSamplerTable != null && savedUISamplers is not null)
        {
            return true;
        }

        try
        {
            using var process = Process.GetCurrentProcess();
            var mainModule = process.MainModule;
            if (mainModule is null)
            {
                return false;
            }

            var modBase = mainModule.BaseAddress;
            var modSize = mainModule.ModuleMemorySize;
            nint tableAddr = 0;

            var fnAddr = UIDrawSetupSignature.ScanText();
            if (fnAddr != 0 && TryExtractUISamplerTableFromCode((byte*)fnAddr, 0x100, modBase, modSize, out var fromCode))
            {
                tableAddr = fromCode;
            }

            if (tableAddr == 0 && TryFindUISamplerTableInPEData((byte*)modBase, modSize, out var fromData))
            {
                tableAddr = fromData;
            }

            if (tableAddr == 0)
            {
                return false;
            }

            var candidate = (uint*)tableAddr;
            var backup = new uint[UI_SAMPLER_TABLE_COUNT];
            for (var index = 0; index < UI_SAMPLER_TABLE_COUNT; index++)
            {
                backup[index] = candidate[index];
            }

            uiSamplerTable  = candidate;
            savedUISamplers = backup;
            return true;
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Warning(ex, "[HighResolutionUI] Failed to resolve UI sampler table.");
            return false;
        }
    }

    internal static bool TryExtractUISamplerTableFromCode
    (
        byte*    fnCode,
        int      maxBytes,
        nint     moduleBase,
        int      moduleSize,
        out nint tableAddress
    )
    {
        tableAddress = 0;
        if (fnCode == null || maxBytes < 0x80 || moduleBase == 0 || moduleSize <= 0)
        {
            return false;
        }

        // 动态定位 `lea r9, [rip + rel32]`（指向镜像基址）与后续 `mov eax, [r9 + idx*4 + disp32]`，不依赖固定字节偏移。
        nint resolvedImageBase = 0;
        for (var i = 0; i <= maxBytes - 7; i++)
        {
            if (fnCode[i] == 0x4C && fnCode[i + 1] == 0x8D && (fnCode[i + 2] & 0xC7) == 0x05)
            {
                var rel = *(int*)(fnCode + i + 3);
                var target = (nint)(fnCode + i + 7) + rel;
                if (target == moduleBase)
                {
                    resolvedImageBase = target;
                    break;
                }
            }
        }

        if (resolvedImageBase == 0)
        {
            return false;
        }

        var moduleEnd = moduleBase + moduleSize;
        for (var i = 0x40; i <= maxBytes - 8; i++)
        {
            // 匹配 REX.XB (43) 8B 84 <SIB: scale=4, base=r9> <disp32>
            if (fnCode[i] == 0x43 && fnCode[i + 1] == 0x8B && fnCode[i + 2] == 0x84 && (fnCode[i + 3] & 0xC7) == 0x81)
            {
                var tableRVA = *(uint*)(fnCode + i + 4);
                var candidateAddr = resolvedImageBase + (nint)tableRVA;
                if (candidateAddr >= moduleBase &&
                    candidateAddr + UI_SAMPLER_TABLE_COUNT * sizeof(uint) <= moduleEnd &&
                    MatchesVanillaUISamplerTable((uint*)candidateAddr))
                {
                    tableAddress = candidateAddr;
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool TryFindUISamplerTableInPEData
    (
        byte*    imageBase,
        int      imageSize,
        out nint tableAddress
    )
    {
        tableAddress = 0;
        if (imageBase == null || imageSize < 0x400 || *(ushort*)imageBase != 0x5A4D)
        {
            return false;
        }

        var peOffset = *(int*)(imageBase + 0x3C);
        if (peOffset < 0 || peOffset + 0x20 >= imageSize || *(uint*)(imageBase + peOffset) != 0x00004550U)
        {
            return false;
        }

        var sectionCount = *(ushort*)(imageBase + peOffset + 6);
        var optHeaderSize = *(ushort*)(imageBase + peOffset + 20);
        var firstSection = peOffset + 24 + optHeaderSize;
        if (firstSection + sectionCount * 40 > imageSize)
        {
            return false;
        }

        nint found = 0;
        var matchCount = 0;

        for (var sec = 0; sec < sectionCount; sec++)
        {
            var hdr = imageBase + firstSection + sec * 40;
            // 仅扫描可写非可执行的数据节（IMAGE_SCN_MEM_WRITE 且非 IMAGE_SCN_MEM_EXECUTE）。
            var characteristics = *(uint*)(hdr + 36);
            if ((characteristics & 0x80000000U) == 0 || (characteristics & 0x20000000U) != 0)
            {
                continue;
            }

            var virtualSize = *(uint*)(hdr + 8);
            var virtualAddress = *(uint*)(hdr + 12);
            var rawSize = *(uint*)(hdr + 16);
            var scanBytes = (long)Math.Min(virtualSize > 0 ? virtualSize : rawSize, (uint)imageSize);
            if (virtualAddress >= (uint)imageSize || virtualAddress + scanBytes > imageSize)
            {
                continue;
            }

            var secStart = imageBase + virtualAddress;
            var limit = scanBytes - UI_SAMPLER_TABLE_COUNT * sizeof(uint);
            for (long off = 0; off <= limit; off += sizeof(uint))
            {
                if (MatchesVanillaUISamplerTable((uint*)(secStart + off)))
                {
                    found = (nint)(secStart + off);
                    if (++matchCount > 1)
                    {
                        return false;
                    }
                }
            }
        }

        if (matchCount != 1)
        {
            return false;
        }

        tableAddress = found;
        return true;
    }

    private static bool MatchesVanillaUISamplerTable(uint* candidate)
    {
        for (var i = 0; i < VanillaUISamplerTableFingerprint.Length; i++)
        {
            if (candidate[i] != VanillaUISamplerTableFingerprint[i])
            {
                return false;
            }
        }

        return true;
    }

    private const int UI_SAMPLER_TARGET_BIAS_STEPS = -24; // -0.75 (24 * 1/32)，优先采样高一级 Mip 细节以减少界面缩绘发虚。

    internal static uint BuildAnisotropicUISamplerDescriptor(uint original)
    {
        // 仅升级原版线性零 Mip 槽位（filter nibble == 0x9），保留点采样与遮罩槽位不变。
        if ((original & UI_SAMPLER_FILTER_MASK) != UI_SAMPLER_FILTER_LINEAR_0LOD)
        {
            return original;
        }

        // 原生解码（0x1402386F0）将 bits 10..19 视为 10 位有符号整数，乘以 0.03125（1/32）作为 MipLODBias。
        var origBiasSigned = ((int)(original << 12)) >> 22;
        var finalBiasSteps = Math.Min(origBiasSigned, UI_SAMPLER_TARGET_BIAS_STEPS);
        var encodedBias = ((uint)finalBiasSteps & 0x3FFU) << UI_SAMPLER_LOD_BIAS_SHIFT;

        var descriptor = original & ~(UI_SAMPLER_FILTER_MASK | UI_SAMPLER_LOD_BIAS_MASK | UI_SAMPLER_ANISO_MASK);
        descriptor |= UI_SAMPLER_FILTER_ANISOTROPIC | UI_SAMPLER_ANISO_16X | encodedBias;
        return descriptor;
    }
}
