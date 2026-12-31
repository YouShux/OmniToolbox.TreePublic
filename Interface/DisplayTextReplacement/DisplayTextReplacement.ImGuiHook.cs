using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Hooking;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class DisplayTextReplacement
{
    private const int MAX_IMGUI_TEXT_BYTES  = 4096;
    private const int MAX_WRAPPER_SCAN_BYTES = 160;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ImFontRenderTextDelegate
    (
        nint     font,
        nint     drawList,
        float    size,
        Vector2* pos,
        uint     col,
        Vector4* clipRect,
        byte*    textBegin,
        byte*    textEnd,
        float    wrapWidth,
        byte     cpuFineClip
    );

    private Hook<ImFontRenderTextDelegate>? imFontRenderTextHook;
    private bool                            imguiHookUnavailable;
    private bool                            imguiDetourErrorLogged;

    [ThreadStatic]
    private static int imguiRenderReentryDepth;

    internal bool IsPluginUIHookUnavailable => imguiHookUnavailable;

    private void InitializeImGuiHook(FeatureLifetime activation)
    {
        imguiHookUnavailable   = false;
        imguiDetourErrorLogged = false;

        if (!TryResolveInternalImFontRenderText(out var internalRenderTextAddress))
        {
            imguiHookUnavailable = true;
            DalamudServices.PluginLog.Warning(
                "[DisplayTextReplacement] Failed to locate internal ImFont::RenderText in cimgui.dll; plugin UI text replacement is disabled.");
            return;
        }

        imFontRenderTextHook = DalamudServices.Hook.HookFromAddress<ImFontRenderTextDelegate>(
            internalRenderTextAddress,
            OnImFontRenderText);
        activation.Add(imFontRenderTextHook);
        activation.OnStopping(imFontRenderTextHook.Disable);
    }

    private void UpdateImGuiHookEnabled(bool enabled)
    {
        if (imFontRenderTextHook is null)
        {
            return;
        }

        if (enabled)
            imFontRenderTextHook.Enable();
        else
            imFontRenderTextHook.Disable();
    }

    private void CleanupImGuiHookState()
    {
        imFontRenderTextHook = null;
        imguiHookUnavailable = false;
    }

    private void OnImFontRenderText
    (
        nint     font,
        nint     drawList,
        float    size,
        Vector2* pos,
        uint     col,
        Vector4* clipRect,
        byte*    textBegin,
        byte*    textEnd,
        float    wrapWidth,
        byte     cpuFineClip
    )
    {
        var hook = imFontRenderTextHook;
        if (hook is null)
        {
            return;
        }

        if (textBegin == null ||
            panelSuppressionDepth > 0 ||
            imguiRenderReentryDepth > 0 ||
            !IsPluginUIActive)
        {
            hook.Original(font, drawList, size, pos, col, clipRect, textBegin, textEnd, wrapWidth, cpuFineClip);
            return;
        }

        var snapshot = Volatile.Read(ref ruleSnapshot);
        if (!snapshot.HasActiveRules)
        {
            hook.Original(font, drawList, size, pos, col, clipRect, textBegin, textEnd, wrapWidth, cpuFineClip);
            return;
        }

        try
        {
            var byteLength = MeasureUtf8ByteLength(textBegin, textEnd);
            if (byteLength <= 0 ||
                byteLength > MAX_IMGUI_TEXT_BYTES ||
                IsEditingActiveInputText(textBegin))
            {
                hook.Original(font, drawList, size, pos, col, clipRect, textBegin, textEnd, wrapWidth, cpuFineClip);
                return;
            }

            var span = new ReadOnlySpan<byte>(textBegin, byteLength);
            if (!snapshot.TryReplaceImGuiUtf8(span, out var replacedUtf8))
            {
                hook.Original(font, drawList, size, pos, col, clipRect, textBegin, textEnd, wrapWidth, cpuFineClip);
                return;
            }

            imguiRenderReentryDepth++;
            try
            {
                if (replacedUtf8.Length == 0)
                {
                    byte empty = 0;
                    hook.Original(font, drawList, size, pos, col, clipRect, &empty, &empty, wrapWidth, cpuFineClip);
                    return;
                }

                fixed (byte* replacedPtr = replacedUtf8)
                {
                    hook.Original(
                        font,
                        drawList,
                        size,
                        pos,
                        col,
                        clipRect,
                        replacedPtr,
                        replacedPtr + replacedUtf8.Length,
                        wrapWidth,
                        cpuFineClip);
                }
            }
            finally
            {
                imguiRenderReentryDepth--;
            }
        }
        catch (Exception ex)
        {
            if (!imguiDetourErrorLogged)
            {
                imguiDetourErrorLogged = true;
                DalamudServices.PluginLog.Warning(ex, "[DisplayTextReplacement] ImFont::RenderText detour error.");
            }

            hook.Original(font, drawList, size, pos, col, clipRect, textBegin, textEnd, wrapWidth, cpuFineClip);
        }
    }

    private static int MeasureUtf8ByteLength(byte* textBegin, byte* textEnd)
    {
        if (textEnd != null)
        {
            var delta = textEnd - textBegin;
            return delta is > 0 and <= MAX_IMGUI_TEXT_BYTES ? (int)delta : -1;
        }

        for (var i = 0; i <= MAX_IMGUI_TEXT_BYTES; i++)
        {
            if (textBegin[i] == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsEditingActiveInputText(byte* textBegin)
    {
        var context = ImGui.GetCurrentContext();
        if (context.Handle == null)
        {
            return false;
        }

        var activeID = context.Handle->ActiveId;
        if (activeID == 0)
        {
            return false;
        }

        ref var inputState = ref context.Handle->InputTextState;
        if (inputState.ID != activeID || inputState.TextA.Data == null || inputState.TextA.Capacity <= 0)
        {
            return false;
        }

        var bufferStart = (nuint)inputState.TextA.Data;
        var bufferEnd   = bufferStart + (nuint)inputState.TextA.Capacity;
        var textAddress = (nuint)textBegin;
        return textAddress >= bufferStart && textAddress < bufferEnd;
    }

    private static bool TryResolveInternalImFontRenderText(out nint internalAddress)
    {
        internalAddress = nint.Zero;

        var moduleBase = GetModuleHandleW("cimgui.dll");
        if (moduleBase == nint.Zero ||
            !NativeLibrary.TryGetExport(moduleBase, "ImFont_RenderText", out var exportAddress) ||
            exportAddress == nint.Zero ||
            !TryReadTextSectionBounds(moduleBase, out var textStart, out var textEnd))
        {
            return false;
        }

        var exportAddr = (nuint)exportAddress;
        if (exportAddr < textStart || exportAddr + 5 > textEnd)
        {
            return false;
        }

        var maxBytes = (int)Math.Min((nuint)MAX_WRAPPER_SCAN_BYTES, textEnd - exportAddr);
        var code     = (byte*)exportAddress;
        var found    = (nuint)0;

        for (var i = 0; i <= maxBytes - 5; i++)
        {
            var op = code[i];
            if (op == 0xC3 && i > 0)
            {
                break;
            }

            if (op == 0xCC && i > 0 && code[i - 1] == 0xCC)
            {
                break;
            }

            if (op is not (0xE8 or 0xE9))
            {
                continue;
            }

            var rel32  = *(int*)(code + i + 1);
            var target = (nuint)((nint)(exportAddr + (nuint)i + 5) + rel32);
            if (target >= textStart && target < textEnd && target != exportAddr)
            {
                found = target;
            }
        }

        if (found == 0)
        {
            return false;
        }

        internalAddress = (nint)found;
        return true;
    }

    private static bool TryReadTextSectionBounds(nint moduleBase, out nuint textStart, out nuint textEnd)
    {
        textStart = 0;
        textEnd   = 0;

        var basePtr = (byte*)moduleBase;
        if (*(ushort*)basePtr != 0x5A4D)
        {
            return false;
        }

        var peOffset = *(int*)(basePtr + 0x3C);
        if (peOffset is <= 0 or > 0x1000)
        {
            return false;
        }

        var peHeader = basePtr + peOffset;
        if (*(uint*)peHeader != 0x00004550)
        {
            return false;
        }

        var sectionCount      = *(ushort*)(peHeader + 6);
        var optionalHeaderLen = *(ushort*)(peHeader + 20);
        var sectionTable      = peHeader + 24 + optionalHeaderLen;

        for (var i = 0; i < sectionCount; i++)
        {
            var section = sectionTable + i * 40;
            // ".text" or first executable section (IMAGE_SCN_MEM_EXECUTE = 0x20000000)
            var characteristics = *(uint*)(section + 36);
            if ((characteristics & 0x20000000u) == 0)
            {
                continue;
            }

            var virtualSize = *(uint*)(section + 8);
            var virtualAddr = *(uint*)(section + 12);
            if (virtualSize == 0)
            {
                continue;
            }

            textStart = (nuint)moduleBase + virtualAddr;
            textEnd   = textStart + virtualSize;
            return true;
        }

        return false;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string lpModuleName);
}
