using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools;
using OmenTools.Interop.Game.Models;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class HighResolutionUI
{
    // 优先使用通配结构体偏移的复合特征码，运行时直接从指令字节反解 FontRenderer 字段偏移以自动适配版本演进。
    private static readonly CompSig FontRendererSelectFontSignature = new(
        "83 B9 ?? ?? ?? ?? 00 4C 8B C1 F3 0F 10 91 ?? ?? ?? ?? 7D ?? F3 0F 10 91 ?? ?? ?? ?? EB ?? F3 0F 10 89 ?? ?? ?? ?? 0F 57 C0 0F 2F C8",
        "83 B9 58 01 00 00 00 4C 8B C1 F3 0F 10 91 2C 01 00 00 7D 0A");
    private static readonly CompSig AtkTextNodeGetTextDrawSizeSignature          = new("E8 ?? ?? ?? ?? 0F B7 6D 08");
    private static readonly CompSig AtkTextNodeResizeNodeForCurrentTextSignature = new("48 85 C9 0F 84 ?? ?? ?? ?? 55 48 83 EC ?? B2");

    internal readonly record struct FontRendererLayout
    (
        int FlagsOff,
        int ScaledSizeYOff,
        int BaseSizeYOff,
        int OverrideScaleOff,
        int CachedFontOff,
        int CachedSizeOff,
        int StateFlagsOff
    )
    {
        public static readonly FontRendererLayout Default7x = new(
            FlagsOff: 0x158,
            ScaledSizeYOff: 0x12C,
            BaseSizeYOff: 0x124,
            OverrideScaleOff: 0x15C,
            CachedFontOff: 0x250,
            CachedSizeOff: 0x258,
            StateFlagsOff: 0x268);
    }

    private const int   FONT_RENDERER_COUNT             = 6;
    private const int   FONT_RENDERER_STRIDE            = 0x278;
    private const int   FONT_RENDERER_PRIMARY_TIER0_OFF = 0x00;
    private const int   FONT_RENDERER_PRIMARY_TIER1_OFF = 0x10;
    private const int   FONT_RENDERER_ALT_TIER0_OFF     = 0x80;
    private const int   FONT_RENDERER_ALT_TIER1_OFF     = 0x90;
    private const byte  FONT_RENDERER_READY_MASK        = 0x02;
    private const byte  FONT_RENDERER_USE_ALT_MASK      = 0x08;
    private const int   CN_FONT_LOAD_STATE_OFFSET       = 0x19C;
    private const int   CN_FONT_FLAGS_OFFSET            = 0x1A2;
    private const int   GLOBAL_FONT_LOAD_STATE_OFFSET   = 0xEC;
    private const int   GLOBAL_FONT_FLAGS_OFFSET        = 0xF2;
    private const int   FONT_LOAD_STATE_READY           = 2;
    private const byte  FONT_FLAGS_LOADED_MASK          = 0x03;
    private const float FONT_SUPERSAMPLE_TIER0_MIN_SIZE = 12.25f;
    private const float FONT_SUPERSAMPLE_TIER1_MIN_SIZE = 10.0f;

    private delegate nint FontRendererSelectFontDelegate(byte* fontRenderer, byte useCache);
    private delegate void AtkTextNodeGetTextDrawSizeDelegate
    (
        AtkTextNode* node,
        ushort*      outWidth,
        ushort*      outHeight,
        byte*        text,
        int          start,
        int          end,
        byte         considerScale
    );
    private delegate void AtkTextNodeResizeNodeForCurrentTextDelegate(AtkTextNode* node);

    private Hook<FontRendererSelectFontDelegate>?              FontRendererSelectFontHook;
    private Hook<AtkTextNodeGetTextDrawSizeDelegate>?          AtkTextNodeGetTextDrawSizeHook;
    private Hook<AtkTextNodeResizeNodeForCurrentTextDelegate>? AtkTextNodeResizeNodeForCurrentTextHook;

    [ThreadStatic]
    private static int fontSupersampleSuspendDepth;

    [ThreadStatic]
    private static bool fontSupersamplePromotedInCall;

    private FontRendererLayout fontRendererLayout = FontRendererLayout.Default7x;
    private bool               fontSupersampleChineseArch;
    private byte               suspendedFontRendererReadyMask;

    private void StartFontSupersample()
    {
        fontSupersampleChineseArch = FontPackFiles.IsChineseFontArchitecture();
        EnsureFontSupersampleHook();
        InvalidateAllFontRendererCaches();
    }

    private void StopFontSupersample()
    {
        ReleaseFontSupersampleHook();
        InvalidateAllFontRendererCaches();
    }

    private void EnsureFontSupersampleHook()
    {
        if (FontRendererSelectFontHook is null)
        {
            var addr = FontRendererSelectFontSignature.ScanText();
            if (addr == 0)
            {
                return;
            }

            if (TryExtractFontRendererLayout((byte*)addr, 0xE0, out var resolvedLayout))
            {
                fontRendererLayout = resolvedLayout;
            }

            FontRendererSelectFontHook = hookRegistry.Register(
                FontRendererSelectFontSignature,
                (FontRendererSelectFontDelegate)FontRendererSelectFontDetour);
            if (FontRendererSelectFontHook is null)
            {
                return;
            }
        }

        // 高档字库（36px 48/36 = 1.3333）与小档字库（14px 19/14 = 1.3571、12px 17/12 = 1.4167）行高比不同，
        // 测量宽度须跟随实际绘制所用的升档字库以保持行内图标与选区对齐，高度则在触发升档时取原生档位下限避免截断少 1px。
        if (AtkTextNodeGetTextDrawSizeHook is null)
        {
            var drawSizeAddr = AtkTextNode.Addresses.GetTextDrawSize.Value;
            if (drawSizeAddr == 0)
            {
                drawSizeAddr = AtkTextNodeGetTextDrawSizeSignature.ScanText();
            }

            if (drawSizeAddr != 0)
            {
                var hook = DService.Instance().Hook.HookFromAddress<AtkTextNodeGetTextDrawSizeDelegate>(
                    drawSizeAddr,
                    AtkTextNodeGetTextDrawSizeDetour);
                hook.Enable();
                AtkTextNodeGetTextDrawSizeHook = hook;
            }
        }

        if (AtkTextNodeResizeNodeForCurrentTextHook is null)
        {
            var resizeAddr = AtkTextNode.Addresses.ResizeNodeForCurrentText.Value;
            if (resizeAddr == 0)
            {
                resizeAddr = AtkTextNodeResizeNodeForCurrentTextSignature.ScanText();
            }

            if (resizeAddr != 0)
            {
                var hook = DService.Instance().Hook.HookFromAddress<AtkTextNodeResizeNodeForCurrentTextDelegate>(
                    resizeAddr,
                    AtkTextNodeResizeNodeForCurrentTextDetour);
                hook.Enable();
                AtkTextNodeResizeNodeForCurrentTextHook = hook;
            }
        }
    }

    private void ReleaseFontSupersampleHook()
    {
        if (AtkTextNodeGetTextDrawSizeHook is not null)
        {
            AtkTextNodeGetTextDrawSizeHook.Dispose();
            AtkTextNodeGetTextDrawSizeHook = null;
        }

        if (AtkTextNodeResizeNodeForCurrentTextHook is not null)
        {
            AtkTextNodeResizeNodeForCurrentTextHook.Dispose();
            AtkTextNodeResizeNodeForCurrentTextHook = null;
        }

        if (FontRendererSelectFontHook is not null)
        {
            hookRegistry.Release(FontRendererSelectFontHook);
            FontRendererSelectFontHook = null;
        }
    }

    private void AtkTextNodeGetTextDrawSizeDetour
    (
        AtkTextNode* node,
        ushort*      outWidth,
        ushort*      outHeight,
        byte*        text,
        int          start,
        int          end,
        byte         considerScale
    )
    {
        if (!IsEnabled || pendingFontCacheRefresh || fontSupersampleSuspendDepth > 0 || node == null)
        {
            AtkTextNodeGetTextDrawSizeHook!.Original(node, outWidth, outHeight, text, start, end, considerScale);
            return;
        }

        var previousPromoted = fontSupersamplePromotedInCall;
        fontSupersamplePromotedInCall = false;
        try
        {
            AtkTextNodeGetTextDrawSizeHook!.Original(node, outWidth, outHeight, text, start, end, considerScale);
            if (!fontSupersamplePromotedInCall || outHeight == null)
            {
                return;
            }

            ushort nativeWidth = 0;
            ushort nativeHeight = 0;
            fontSupersampleSuspendDepth++;
            try
            {
                AtkTextNodeGetTextDrawSizeHook.Original(node, &nativeWidth, &nativeHeight, text, start, end, considerScale);
            }
            finally
            {
                fontSupersampleSuspendDepth--;
            }

            if (nativeHeight > *outHeight)
            {
                *outHeight = nativeHeight;
            }
        }
        finally
        {
            fontSupersamplePromotedInCall = previousPromoted;
        }
    }

    private void AtkTextNodeResizeNodeForCurrentTextDetour(AtkTextNode* node)
    {
        if (!IsEnabled || pendingFontCacheRefresh || fontSupersampleSuspendDepth > 0 || node == null)
        {
            AtkTextNodeResizeNodeForCurrentTextHook!.Original(node);
            return;
        }

        var previousPromoted = fontSupersamplePromotedInCall;
        fontSupersamplePromotedInCall = false;
        try
        {
            AtkTextNodeResizeNodeForCurrentTextHook!.Original(node);
            if (!fontSupersamplePromotedInCall)
            {
                return;
            }

            var supersampledWidth = node->AtkResNode.Width;
            var supersampledHeight = node->AtkResNode.Height;
            fontSupersampleSuspendDepth++;
            try
            {
                AtkTextNodeResizeNodeForCurrentTextHook.Original(node);
            }
            finally
            {
                fontSupersampleSuspendDepth--;
            }

            node->AtkResNode.Width = supersampledWidth;
            if (supersampledHeight > node->AtkResNode.Height)
            {
                node->AtkResNode.Height = supersampledHeight;
            }
        }
        finally
        {
            fontSupersamplePromotedInCall = previousPromoted;
        }
    }

    private nint FontRendererSelectFontDetour(byte* fontRenderer, byte useCache)
    {
        if (fontSupersampleSuspendDepth > 0)
        {
            // 测量期须绕过 useCache，避免命中上一次 DrawText/BuildFontCache 留下的同字号升档缓存指针。
            return FontRendererSelectFontHook!.Original(fontRenderer, 0);
        }

        if (IsEnabled && !pendingFontCacheRefresh && fontRenderer != null)
        {
            var layout = fontRendererLayout;
            var effectiveSize = ComputeEffectiveFontSize(fontRenderer, layout);
            if (effectiveSize >= FONT_SUPERSAMPLE_TIER1_MIN_SIZE)
            {
                // 大于 12.25px 直接升至 tier0（36px 4K 档）；10–12.25px（如 100% 缩放的 12px 文本）升至 tier1（18px，1.5x 超采），
                // 避免无 Mipmap 字库纹理做 3:1 缩绘导致细笔画丢像素。
                var useAlt = (*(fontRenderer + layout.StateFlagsOff) & FONT_RENDERER_USE_ALT_MASK) != 0;
                var promoteToTier0 = effectiveSize > FONT_SUPERSAMPLE_TIER0_MIN_SIZE;
                var tierOff = promoteToTier0
                    ? (useAlt ? FONT_RENDERER_ALT_TIER0_OFF : FONT_RENDERER_PRIMARY_TIER0_OFF)
                    : (useAlt ? FONT_RENDERER_ALT_TIER1_OFF : FONT_RENDERER_PRIMARY_TIER1_OFF);
                var targetFont = *(byte**)(fontRenderer + tierOff);
                var stateOffset = fontSupersampleChineseArch ? CN_FONT_LOAD_STATE_OFFSET : GLOBAL_FONT_LOAD_STATE_OFFSET;
                var flagsOffset = fontSupersampleChineseArch ? CN_FONT_FLAGS_OFFSET : GLOBAL_FONT_FLAGS_OFFSET;

                if (targetFont != null &&
                    *(int*)(targetFont + stateOffset) == FONT_LOAD_STATE_READY &&
                    (*(targetFont + flagsOffset) & FONT_FLAGS_LOADED_MASK) == FONT_FLAGS_LOADED_MASK)
                {
                    *(byte**)(fontRenderer + layout.CachedFontOff) = targetFont;
                    *(float*)(fontRenderer + layout.CachedSizeOff) = effectiveSize;
                    fontSupersamplePromotedInCall = true;
                    return (nint)targetFont;
                }
            }
        }

        return FontRendererSelectFontHook!.Original(fontRenderer, useCache);
    }

    internal static float ComputeEffectiveFontSize(byte* fontRenderer) =>
        ComputeEffectiveFontSize(fontRenderer, FontRendererLayout.Default7x);

    internal static float ComputeEffectiveFontSize(byte* fontRenderer, FontRendererLayout layout)
    {
        if (*(int*)(fontRenderer + layout.FlagsOff) < 0)
        {
            return *(float*)(fontRenderer + layout.BaseSizeYOff);
        }

        var overrideScale = *(float*)(fontRenderer + layout.OverrideScaleOff);
        return overrideScale > 0f
            ? overrideScale * *(float*)(fontRenderer + layout.BaseSizeYOff)
            : *(float*)(fontRenderer + layout.ScaledSizeYOff);
    }

    internal static bool TryExtractFontRendererLayout(byte* fnCode, int maxBytes, out FontRendererLayout layout)
    {
        layout = FontRendererLayout.Default7x;
        if (fnCode == null || maxBytes < 0xC0)
        {
            return false;
        }

        // 校验入口指令布局：+0x00 为 83 B9 <FlagsOff:4> 00，+0x0A 为 F3 0F 10 91 <ScaledSizeYOff:4>，
        // +0x14 为 F3 0F 10 91 <BaseSizeYOff:4>，+0x1E 为 F3 0F 10 89 <OverrideScaleOff:4>。
        if (fnCode[0] != 0x83 || fnCode[1] != 0xB9 || fnCode[6] != 0x00 ||
            fnCode[10] != 0xF3 || fnCode[11] != 0x0F || fnCode[12] != 0x10 || fnCode[13] != 0x91 ||
            fnCode[20] != 0xF3 || fnCode[21] != 0x0F || fnCode[22] != 0x10 || fnCode[23] != 0x91 ||
            fnCode[30] != 0xF3 || fnCode[31] != 0x0F || fnCode[32] != 0x10 || fnCode[33] != 0x89)
        {
            return false;
        }

        var flagsOff = *(int*)(fnCode + 2);
        var scaledSizeYOff = *(int*)(fnCode + 14);
        var baseSizeYOff = *(int*)(fnCode + 24);
        var overrideScaleOff = *(int*)(fnCode + 34);

        var cachedFontOff = FontRendererLayout.Default7x.CachedFontOff;
        var cachedSizeOff = FontRendererLayout.Default7x.CachedSizeOff;
        var stateFlagsOff = FontRendererLayout.Default7x.StateFlagsOff;

        for (var i = 0x35; i <= maxBytes - 8; i++)
        {
            if (cachedFontOff == FontRendererLayout.Default7x.CachedFontOff &&
                fnCode[i] == 0x48 && fnCode[i + 1] == 0x8B && fnCode[i + 2] == 0x81)
            {
                var candidate = *(int*)(fnCode + i + 3);
                if (IsPlausibleFontRendererOffset(candidate))
                {
                    cachedFontOff = candidate;
                }
            }
            else if (i >= 0x40 && i <= 0x60 &&
                     fnCode[i] == 0xF3 && fnCode[i + 1] == 0x0F && fnCode[i + 2] == 0x10 && fnCode[i + 3] == 0x89)
            {
                var candidate = *(int*)(fnCode + i + 4);
                if (IsPlausibleFontRendererOffset(candidate))
                {
                    cachedSizeOff = candidate;
                }
            }
            else if (i >= 0x80 &&
                     fnCode[i] == 0x41 && fnCode[i + 1] == 0xF6 && fnCode[i + 2] == 0x80 && fnCode[i + 7] == FONT_RENDERER_USE_ALT_MASK)
            {
                var candidate = *(int*)(fnCode + i + 3);
                if (IsPlausibleFontRendererOffset(candidate))
                {
                    stateFlagsOff = candidate;
                }
            }
        }

        if (!IsPlausibleFontRendererOffset(flagsOff) ||
            !IsPlausibleFontRendererOffset(scaledSizeYOff) ||
            !IsPlausibleFontRendererOffset(baseSizeYOff) ||
            !IsPlausibleFontRendererOffset(overrideScaleOff))
        {
            return false;
        }

        layout = new(flagsOff, scaledSizeYOff, baseSizeYOff, overrideScaleOff, cachedFontOff, cachedSizeOff, stateFlagsOff);
        return true;
    }

    private static bool IsPlausibleFontRendererOffset(int offset) => offset is >= 0x80 and <= 0x400;

    private void InvalidateAllFontRendererCaches()
    {
        var renderersBase = GetFontRenderersBase();
        if (renderersBase == null)
        {
            return;
        }

        var layout = fontRendererLayout;
        for (var index = 0; index < FONT_RENDERER_COUNT; index++)
        {
            var renderer = renderersBase + index * FONT_RENDERER_STRIDE;
            *(nint*)(renderer + layout.CachedFontOff) = 0;
            *(float*)(renderer + layout.CachedSizeOff) = 0f;
        }
    }

    // AtkModule::Vtbl[43] 异步重载期间 UnloadFontSlots 不清除 FontSet+0x268 就绪位 0x02，
    // 半加载帧内若已加载字槽写入共享 AtkFontAnalyzer 后由未加载字槽进入 0x651DA0 提前返回，
    // 上层 0x64F960 会沿用旧行尾指针做 0x1FFF 字节 memcpy 越界崩端；重载期暂清该位并在 SetupState==2 后恢复。
    private void SuspendFontRendererDrawing()
    {
        var renderersBase = GetFontRenderersBase();
        if (renderersBase == null)
        {
            return;
        }

        suspendedFontRendererReadyMask = SuspendReadyFlags(renderersBase, fontRendererLayout, suspendedFontRendererReadyMask);
    }

    private void RestoreFontRendererDrawing()
    {
        var savedMask = suspendedFontRendererReadyMask;
        if (savedMask == 0)
        {
            return;
        }

        suspendedFontRendererReadyMask = 0;
        var renderersBase = GetFontRenderersBase();
        if (renderersBase == null)
        {
            return;
        }

        RestoreReadyFlags(renderersBase, fontRendererLayout, savedMask);
    }

    private static byte* GetFontRenderersBase()
    {
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkFontManager == null)
        {
            return null;
        }

        var renderersBase = *(byte**)stage->AtkFontManager;
        return (ulong)renderersBase is >= 0x10000UL and <= 0x7FFFFFFFFFFFUL ? renderersBase : null;
    }

    internal static byte SuspendReadyFlags(byte* renderersBase, FontRendererLayout layout, byte previousMask)
    {
        if (renderersBase == null || !IsPlausibleFontRendererOffset(layout.StateFlagsOff))
        {
            return previousMask;
        }

        var mask = previousMask;
        for (var index = 0; index < FONT_RENDERER_COUNT; index++)
        {
            var flagsPtr = renderersBase + index * FONT_RENDERER_STRIDE + layout.StateFlagsOff;
            if ((*flagsPtr & FONT_RENDERER_READY_MASK) != 0)
            {
                mask      |= (byte)(1 << index);
                *flagsPtr &= unchecked((byte)~FONT_RENDERER_READY_MASK);
            }
        }

        return mask;
    }

    internal static void RestoreReadyFlags(byte* renderersBase, FontRendererLayout layout, byte savedMask)
    {
        if (renderersBase == null || savedMask == 0 || !IsPlausibleFontRendererOffset(layout.StateFlagsOff))
        {
            return;
        }

        for (var index = 0; index < FONT_RENDERER_COUNT; index++)
        {
            if ((savedMask & (1 << index)) != 0)
            {
                var flagsPtr = renderersBase + index * FONT_RENDERER_STRIDE + layout.StateFlagsOff;
                *flagsPtr |= FONT_RENDERER_READY_MASK;
            }
        }
    }
}
