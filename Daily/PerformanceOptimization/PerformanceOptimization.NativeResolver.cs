using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Culling;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using OmenTools.Interop.Game.Models;

namespace OmniToolbox.TreePublic;

public sealed partial class PerformanceOptimization
{
    internal sealed record ResolvedEngineLayout
    (
        nint ModuleBase,
        int  ModuleSize,
        nint WakeAddress,
        nint SetEventAddress,
        nint WorkerWaitAddress,
        nint BarrierCallAddress,
        nint BarrierTargetAddress,
        nint QueueReadIdxAddress,
        nint QueueWriteIdxAddress,
        nint QueueSlotsBaseAddress,
        nint RenderLoop1AAddress,
        nint RenderLoop1BAddress,
        nint RenderLoop2Address,
        nint RenderUnregExitAddress,
        nint RenderListHeadAddress,
        nint RenderListLockAddress,
        nint TexLoop1Address,
        nint TexLoop2Address,
        nint Buf1ALoop1Address,
        nint Buf1ALoop2Address,
        nint Buf1BLoop1Address,
        nint Buf1BLoop2Address,
        nint Buf2Loop1Address,
        nint Buf2Loop2Address,
        nint CBufLoop1Address,
        nint FontMapEmplaceAddress,
        nint FontMapDestroyAddress,
        bool FontBucketLayoutVerified,
        nint FontGlyphCallAddress,
        nint FontGlyphTargetAddress,
        nint FontKerningAddress,
        nint AddonByIDAddress,
        nint AddonByNameAAddress,
        nint AddonByNameBAddress,
        nint NodeByIDAddress,
        nint TextNodeByIDAddress,
        nint ImageNodeByIDAddress,
        nint CompObjByIDAddress,
        nint CompByNodeIDAAddress,
        nint CompByNodeIDBAddress,
        nint SetTextResizeCallAddress,
        nint SetTextResizeTargetAddress,
        nint SetTextGlobalScaleAddress,
        nint CullingClearCountAddress,
        nint HiddenHotbarBarSite,
        nint HiddenHotbarCrossSite,
        nint PrepareWaitArgArraySite,
        nint PrepareWaitNoArgSite,
        nint AnimHelpPerItemAddress,
        nint AnimHelpBlocksAddress,
        nint AnimSlopeIkCheckAddress,
        nint CellCullBlockHelpAddress,
        nint CellCullPerItemHelpAddress,
        nint SetupCullBlockHelpAddress,
        nint SetupCullPerItemHelpAddress,
        nint RenderCommandMergeSortAddress,
        bool AllocatorPoolFreeVerified
    )
    {
        public bool IsWakeReady =>
            WakeAddress != nint.Zero &&
            SetEventAddress != nint.Zero &&
            QueueReadIdxAddress != nint.Zero &&
            QueueWriteIdxAddress != nint.Zero &&
            QueueSlotsBaseAddress != nint.Zero;

        public bool IsBarrierReady =>
            BarrierCallAddress != nint.Zero &&
            BarrierTargetAddress != nint.Zero;

        public bool IsSpinReady =>
            WorkerWaitAddress != nint.Zero &&
            QueueReadIdxAddress != nint.Zero &&
            QueueWriteIdxAddress != nint.Zero;

        public bool IsRenderReady =>
            RenderLoop1AAddress != nint.Zero &&
            RenderLoop1BAddress != nint.Zero &&
            RenderLoop2Address != nint.Zero &&
            RenderUnregExitAddress != nint.Zero &&
            RenderListHeadAddress != nint.Zero &&
            RenderListLockAddress != nint.Zero;

        public bool IsFontDirectReady =>
            FontMapEmplaceAddress != nint.Zero &&
            FontBucketLayoutVerified;

        public bool IsFontFlatCacheReady =>
            FontMapEmplaceAddress != nint.Zero &&
            FontMapDestroyAddress != nint.Zero;

        public bool IsFontGlyphDirectReady =>
            IsFontFlatCacheReady &&
            FontGlyphCallAddress != nint.Zero &&
            FontGlyphTargetAddress != nint.Zero;

        public bool IsFontKerningReady =>
            FontKerningAddress != nint.Zero;

        public bool IsAddonByIDReady =>
            AddonByIDAddress != nint.Zero;

        public bool IsAddonByNameReady =>
            AddonByNameAAddress != nint.Zero;

        public bool IsNodeByIDReady =>
            NodeByIDAddress != nint.Zero ||
            TextNodeByIDAddress != nint.Zero ||
            ImageNodeByIDAddress != nint.Zero ||
            CompObjByIDAddress != nint.Zero ||
            CompByNodeIDAAddress != nint.Zero;

        public bool IsSetTextResizeReady =>
            SetTextResizeCallAddress != nint.Zero &&
            SetTextResizeTargetAddress != nint.Zero &&
            SetTextGlobalScaleAddress != nint.Zero;

        public bool IsCullingClearTrimReady =>
            CullingClearCountAddress != nint.Zero;

        public bool IsHiddenHotbarSkipReady =>
            HiddenHotbarBarSite != nint.Zero &&
            HiddenHotbarCrossSite != nint.Zero;

        public bool IsPrepareWaitSkipReady =>
            PrepareWaitArgArraySite != nint.Zero &&
            PrepareWaitNoArgSite != nint.Zero;

        public bool IsAnimTailParallelReady =>
            AnimHelpPerItemAddress != nint.Zero &&
            AnimHelpBlocksAddress != nint.Zero &&
            AnimSlopeIkCheckAddress != nint.Zero;

        public bool IsCullPerItemReady =>
            CellCullBlockHelpAddress != nint.Zero &&
            CellCullPerItemHelpAddress != nint.Zero &&
            SetupCullBlockHelpAddress != nint.Zero &&
            SetupCullPerItemHelpAddress != nint.Zero;

        public bool IsGatherCommandsReady =>
            RenderCommandMergeSortAddress != nint.Zero;
    }

    internal static unsafe class EngineLayoutResolver
    {
        // Verified against ffxiv_dx11.exe (2026.11.25.0000.0000, TimeDateStamp 0x6B05C74F, SizeOfImage 0x3812000).
        private static readonly CompSig WakeSig = new(
            "48 89 5C 24 08 57 48 83 EC 20 33 DB 48 8B F9 39 59 10 76 ?? 0F 1F 40 00 0F 1F 84 00 00 00 00 00 48 8B 4F 08 48 8B 0C D9 0F B6 41 35");

        private static readonly CompSig WorkerWaitSig = new(
            "B8 FF FF FF FF F0 0F C1 46 38 83 F8 01 75 11 48 8B 4E 40 BA FF FF FF FF FF 15 ?? ?? ?? ?? 66 90 48 8B 6E 28 48 8D 0D ?? ?? ?? ??");

        private static readonly CompSig BarrierLoopSig = new(
            "48 8B 4F 10 41 8B D1 4C 8B 04 D1 8B CD F0 41 0F C1 48 38 85 C9 0F B6 C0 0F 45 C3 41 FF C1 44 3B 4F 18 72 DC 84 C0 74 07 E8 ?? ?? ?? ?? EB C1");

        private static readonly CompSig RenderLoop1ASig = new(
            "48 8D 0D ?? ?? ?? ?? FF 15 ?? ?? ?? ?? 48 8B 1D ?? ?? ?? ?? 48 85 DB 74 12 48 8B 03 48 8B CB FF 50 10 48 8B 5B 10 48 85 DB 75 EE");

        private static readonly CompSig RenderLoop1BSig = new(
            "48 8D 0D ?? ?? ?? ?? FF 15 ?? ?? ?? ?? 48 8B 1D ?? ?? ?? ?? 48 85 DB 74 1A 0F 1F 84 00 00 00 00 00 48 8B 03 48 8B CB FF 50 10 48 8B 5B 10 48 85 DB 75 EE");

        private static readonly CompSig RenderLoop2Sig = new(
            "48 8D 0D ?? ?? ?? ?? FF 15 ?? ?? ?? ?? 48 8B 1D ?? ?? ?? ?? 48 85 DB 74 14 66 90 48 8B 03 48 8B CB FF 50 08 48 8B 5B 10 48 85 DB 75 EE");

        private static readonly CompSig RenderUnregExitSig = new(
            "48 89 53 08 48 89 53 10 48 8D 0D ?? ?? ?? ?? 48 83 C4 20 5B 48 FF 25 ?? ?? ?? ??");

        private static readonly CompSig FontMapEmplaceSig = new(
            "48 89 5C 24 10 48 89 6C 24 18 56 41 56 41 57 48 83 EC 30 41 0F B6 18 48 8B E9 48 B9 B3 01 00 00 00 01 00 00 48 B8 25 23 22 84 E4 9C F2 CB");

        private static readonly CompSig FontBucketLayoutSig = new(
            "48 8B 4D 18 48 8B D3 48 23 55 30 48 03 D2 48 8B 44 D1 08 49 3B C7 74 ?? 48 8B 14 D1 41 8B 08 3B 48 10 74 ?? 48 3B C2 74 ?? 48 8B 40 08 3B 48 10 75 F2");

        private static readonly CompSig FontMapDestroySig = new(
            "40 57 48 83 EC 20 48 8B 11 48 8B F9 48 8B 42 08 48 C7 00 00 00 00 00 48 8B 0A 48 85 C9 74 2D");

        private static readonly CompSig FontGlyphCallSig = new(
            "85 DB 74 21 48 8B 49 38 4C 8B C5 8B D3 E8 ?? ?? ?? ?? 4C 8B F0 48 85 C0 0F 85");

        private static readonly CompSig FontGlyphLookupSig = new(
            "89 54 24 10 48 83 EC 38 41 F6 80 A2 01 00 00 04 4D 8B C8 74 2A 41 0F B6 80 A3 01 00 00");

        private static readonly CompSig FontKerningSig = new(
            "48 89 5C 24 08 48 89 7C 24 10 41 8B 99 5C 01 00 00 45 33 D2 44 8B DA 44 8B CB 49 C1 E3 20 41 8B C0 4C 0B D8");

        private static readonly CompSig GetAddonByIDSig = new(
            "44 0F B7 CA 4C 8B D1 66 85 D2 74 41 44 0F BF 81 08 71 00 00 33 C0 45 85 C0 74 32 41 BB 00 01 00 00 66 85 C0 78 14 66 41 3B C3 73 0E 48 0F BF C8 49 8B 94 CA 08 69 00 00 EB 02 33 D2 66 44 39 8A E4 01 00 00 74 0A FF C0 41 3B C0 72 D4 33 C0 C3 48 8B C2 C3");

        private static readonly CompSig GetAddonByNameSig = new(
            "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 0F BF 99 08 71 00 00 45 33 C9 45 8B D8 48 8B F2 48 8B F9 85 DB 74 5A BD 00 01 00 00");

        private static readonly CompSig GetNodeByIDSig = new(
            "F6 81 AE 00 00 00 01 44 8B D2 74 42 85 D2 74 3E 48 8B 41 38 45 33 C0 48 85 C0 74 35 44 8B 48 04");

        private static readonly CompSig GetTextNodeByIDSig = new(
            "F6 81 AE 00 00 00 01 44 8B D2 74 4B 85 D2 74 47 48 8B 41 38 45 33 C9 48 85 C0 74 2A 44 8B 40 04 45 85 C0 74 21 33 C9 45 85 C0 74 1A 4C 8B 58 08 49 8B 14 CB 44 39 52 08 74 09 FF C1 41 3B C8 72 EF EB 03 4C 8B CA 4D 85 C9 74 0C 66 41 83 79 40 03");

        private static readonly CompSig GetImageNodeByIDSig = new(
            "F6 81 AE 00 00 00 01 44 8B D2 74 4B 85 D2 74 47 48 8B 41 38 45 33 C9 48 85 C0 74 2A 44 8B 40 04 45 85 C0 74 21 33 C9 45 85 C0 74 1A 4C 8B 58 08 49 8B 14 CB 44 39 52 08 74 09 FF C1 41 3B C8 72 EF EB 03 4C 8B CA 4D 85 C9 74 0C 66 41 83 79 40 02");

        private static readonly CompSig GetComponentObjectByIDSig = new(
            "48 83 EC 08 45 33 C9 44 8B DA F6 81 AE 00 00 00 01 74 61 85 D2 74 5D 48 8B 41 38 45 8B D1 48 85 C0 74 39 44 8B 40 04");

        private static readonly CompSig GetComponentByNodeIDSig = new(
            "F6 81 AE 00 00 00 01 44 8B D2 0F 84 9F 00 00 00 85 D2 0F 84 97 00 00 00 48 8B 41 38 45 33 C9 48 85 C0 74 32 44 8B 40 04");

        private static readonly CompSig SetTextResizeCallSig = new(
            "F6 83 70 01 00 00 01 4C 8B BC 24 D0 00 00 00 74 08 48 8B CB E8 ?? ?? ?? ?? F6 83 71 01 00 00 40 74 0D 45 84 F6");

        private static readonly CompSig TexLoop1Sig = new(
            "48 8B C4 53 48 83 EC 60 48 83 79 48 00 48 8B D9 0F 84 ?? ?? ?? ?? 8B 51 3C");

        private static readonly CompSig TexLoop2Sig = new(
            "40 53 48 83 EC 40 8B 41 3C 48 8B D9 25 10 00 10 00 3D 10 00 10 00");

        private static readonly CompSig Buf1Loop1Sig = new(
            "40 53 48 83 EC 20 8B 05 ?? ?? ?? ?? 48 8B D9 48 8B 54 C1 20 48 85 D2 74 ?? F6 41 1C 11");

        private static readonly CompSig Buf1Loop2Sig = new(
            "40 53 48 83 EC 40 8B 05 ?? ?? ?? ?? 48 8B D9 48 8B 54 C1 20 48 85 D2 74 ?? 8B 49 1C F6 C1 11");

        private static readonly CompSig Buf2Loop1Sig = new(
            "40 53 48 83 EC 20 8B 05 ?? ?? ?? ?? 48 8B D9 48 8B 54 C1 28 48 85 D2 74 ?? 8B 41 20 A8 11");

        private static readonly CompSig Buf2Loop2Sig = new(
            "40 53 48 83 EC 40 8B 05 ?? ?? ?? ?? 48 8B D9 4C 8B 54 C1 28 4D 85 D2 74 ?? 8B 51 20 F6 C2 11");

        private static readonly CompSig CBufLoop1Sig = new(
            "48 89 5C 24 10 57 48 83 EC 40 8B 05 ?? ?? ?? ?? 48 8B D9 48 8B 7C C1 18 48 85 FF 74 ?? 48 83 79 30 00");

        private static readonly CompSig CullingClearCountSig = new(
            "B9 00 A0 00 00 4C 8B B4 24 ?? ?? ?? ?? 4C 8B AC 24 ?? ?? ?? ?? 4C 8B A4 24");

        private static readonly CompSig HiddenHotbarBarSig = new(
            "48 8D 4C 24 ?? E8 ?? ?? ?? ?? 48 8B 8F ?? ?? ?? ?? 4C 8D 44 24 ?? 48 8B D3 E8 ?? ?? ?? ?? FF C6 83 C5 11");

        private static readonly CompSig HiddenHotbarCrossSig = new(
            "48 8D 4C 24 ?? E8 ?? ?? ?? ?? 48 8B 8F ?? ?? ?? ?? 4C 8D 44 24 ?? 49 8B D6 E8 ?? ?? ?? ?? FF C6 83 C3 11");

        private static readonly byte[] RenderCommandLayoutBytes =
            [0x48, 0x8D, 0x04, 0x40, 0x4C, 0x8D, 0x24, 0xC1, 0x8B, 0x44, 0xC1, 0x14, 0x8B, 0xE8, 0xC1, 0xE5, 0x0E];

        private static readonly byte[] SlopeIkCheckPrologue =
            [0xF6, 0x41, 0x10, 0x01, 0x74, 0x11, 0x48, 0x83, 0x79, 0x18, 0x00, 0x74, 0x0A, 0x48, 0x83, 0x79, 0x20, 0x00, 0x74, 0x03, 0xB0, 0x01, 0xC3, 0x32, 0xC0, 0xC3];

        public static ResolvedEngineLayout ResolveForCurrentProcess()
        {
            var module     = Process.GetCurrentProcess().MainModule;
            var moduleBase = module?.BaseAddress ?? nint.Zero;
            var moduleSize = module?.ModuleMemorySize ?? 0;

            if (moduleBase == nint.Zero || moduleSize < 0x10000 ||
                !TryGetTextBounds(moduleBase, moduleSize, out var textStart, out var textLength))
            {
                return CreateEmpty(moduleBase, moduleSize);
            }

            var textSpan = new ReadOnlySpan<byte>((void*)textStart, textLength);

            var wakeAddr     = FindUnique(textSpan, textStart, WakeSig.Signature);
            var setEventAddr = ResolveSetEvent(wakeAddr);

            var workerWaitAddr = FindUnique(textSpan, textStart, WorkerWaitSig.Signature);
            nint queueReadAddr  = nint.Zero;
            nint queueWriteAddr = nint.Zero;
            nint queueSlotsAddr = nint.Zero;
            if (workerWaitAddr != nint.Zero)
            {
                DecodeWorkerQueueGlobals(
                    workerWaitAddr,
                    moduleBase,
                    moduleSize,
                    out queueReadAddr,
                    out queueWriteAddr,
                    out queueSlotsAddr);
            }

            nint barrierCallAddr   = nint.Zero;
            nint barrierTargetAddr = nint.Zero;
            var barrierMatch = FindUnique(textSpan, textStart, BarrierLoopSig.Signature);
            if (barrierMatch != nint.Zero)
            {
                var callSite = barrierMatch + 0x28;
                var target   = DecodeRipTarget(callSite, 1, 5);
                if (IsInModule(target, moduleBase, moduleSize))
                {
                    barrierCallAddr   = callSite;
                    barrierTargetAddr = target;
                }
            }

            var loop1AMatch   = FindUnique(textSpan, textStart, RenderLoop1ASig.Signature);
            var loop1BMatch   = FindUnique(textSpan, textStart, RenderLoop1BSig.Signature);
            var loop2Match    = FindUnique(textSpan, textStart, RenderLoop2Sig.Signature);
            var unregExitFind = FindUnique(textSpan, textStart, RenderUnregExitSig.Signature);

            nint loop1APatch   = nint.Zero;
            nint loop1BPatch   = nint.Zero;
            nint loop2Patch    = nint.Zero;
            nint unregExitSite = nint.Zero;
            nint listHead      = nint.Zero;
            nint listLock      = nint.Zero;

            if (loop1AMatch != nint.Zero && loop1BMatch != nint.Zero &&
                loop2Match != nint.Zero && unregExitFind != nint.Zero)
            {
                var lock1A = DecodeRipTarget(loop1AMatch, 3, 7);
                var head1A = DecodeRipTarget(loop1AMatch + 13, 3, 7);
                var lock1B = DecodeRipTarget(loop1BMatch, 3, 7);
                var head1B = DecodeRipTarget(loop1BMatch + 13, 3, 7);
                var lock2  = DecodeRipTarget(loop2Match, 3, 7);
                var head2  = DecodeRipTarget(loop2Match + 13, 3, 7);
                var lockU  = DecodeRipTarget(unregExitFind + 8, 3, 7);

                if (IsInModule(lock1A, moduleBase, moduleSize) &&
                    IsInModule(head1A, moduleBase, moduleSize) &&
                    lock1A == lock1B && lock1A == lock2 && lock1A == lockU &&
                    head1A == head1B && head1A == head2)
                {
                    loop1APatch   = loop1AMatch + 13;
                    loop1BPatch   = loop1BMatch + 13;
                    loop2Patch    = loop2Match + 13;
                    unregExitSite = unregExitFind + 8;
                    listHead      = head1A;
                    listLock      = lock1A;
                }
            }

            var texLoop1  = FindUnique(textSpan, textStart, TexLoop1Sig.Signature);
            var texLoop2  = FindUnique(textSpan, textStart, TexLoop2Sig.Signature);
            var buf2Loop1 = FindUnique(textSpan, textStart, Buf2Loop1Sig.Signature);
            var buf2Loop2 = FindUnique(textSpan, textStart, Buf2Loop2Sig.Signature);
            var cbufLoop1 = FindUnique(textSpan, textStart, CBufLoop1Sig.Signature);

            var buf1Loop1Matches = FindAll(textSpan, textStart, Buf1Loop1Sig.Signature, maxMatches: 3);
            var buf1Loop2Matches = FindAll(textSpan, textStart, Buf1Loop2Sig.Signature, maxMatches: 3);
            var buf1ALoop1 = buf1Loop1Matches.Count is >= 1 and <= 2 ? buf1Loop1Matches[0] : nint.Zero;
            var buf1BLoop1 = buf1Loop1Matches.Count == 2 ? buf1Loop1Matches[1] : nint.Zero;
            var buf1ALoop2 = buf1Loop2Matches.Count is >= 1 and <= 2 ? buf1Loop2Matches[0] : nint.Zero;
            var buf1BLoop2 = buf1Loop2Matches.Count == 2 ? buf1Loop2Matches[1] : nint.Zero;

            var fontEmplace = FindUnique(textSpan, textStart, FontMapEmplaceSig.Signature);
            var fontBucket  = FindUnique(textSpan, textStart, FontBucketLayoutSig.Signature);
            var fontDestroy = FindUnique(textSpan, textStart, FontMapDestroySig.Signature);
            var fontBucketVerified =
                fontEmplace != nint.Zero &&
                fontBucket > fontEmplace &&
                fontBucket - fontEmplace < 0x100;

            nint fontGlyphCall   = nint.Zero;
            nint fontGlyphTarget = nint.Zero;
            var glyphCallMatch = FindUnique(textSpan, textStart, FontGlyphCallSig.Signature);
            var glyphFnMatch   = FindUnique(textSpan, textStart, FontGlyphLookupSig.Signature);
            if (glyphCallMatch != nint.Zero && glyphFnMatch != nint.Zero && fontEmplace != nint.Zero)
            {
                var callSite   = glyphCallMatch + 13;
                var callTarget = DecodeRipTarget(callSite, 1, 5);
                // Cross-verify that sub_14064F090+0x50 calls FontMapEmplace (sub_1406E8A60) and reads [rax+0x18].
                var innerTail  = new ReadOnlySpan<byte>((void*)(glyphFnMatch + 0x50), 12);
                var emplaceRef = innerTail[0] == 0xE8 ? DecodeRipTarget(glyphFnMatch + 0x50, 1, 5) : nint.Zero;
                if (callTarget == glyphFnMatch &&
                    emplaceRef == fontEmplace &&
                    innerTail[5] == 0x48 && innerTail[6] == 0x8B && innerTail[7] == 0x00 &&
                    innerTail[8] == 0x48 && innerTail[9] == 0x8B && innerTail[10] == 0x40 && innerTail[11] == 0x18)
                {
                    fontGlyphCall   = callSite;
                    fontGlyphTarget = glyphFnMatch;
                }
            }

            var fontKerning = FindUnique(textSpan, textStart, FontKerningSig.Signature);
            var addonByID   = FindUnique(textSpan, textStart, GetAddonByIDSig.Signature);

            var addonByNameMatches = FindAll(textSpan, textStart, GetAddonByNameSig.Signature, maxMatches: 3);
            var addonByNameA = addonByNameMatches.Count is >= 1 and <= 2 ? addonByNameMatches[0] : nint.Zero;
            var addonByNameB = addonByNameMatches.Count == 2 ? addonByNameMatches[1] : nint.Zero;

            var nodeByID      = FindUnique(textSpan, textStart, GetNodeByIDSig.Signature);
            var textNodeByID  = FindUnique(textSpan, textStart, GetTextNodeByIDSig.Signature);
            var imageNodeByID = FindUnique(textSpan, textStart, GetImageNodeByIDSig.Signature);

            // 0x673A60 has 5 bytes of 0xCC hotpatch padding at [-5..-1]; its 3-xref twin 0x6E5FE0 is preceded by C3 at [-5].
            nint compObjByID = nint.Zero;
            var compObjMatches = FindAll(textSpan, textStart, GetComponentObjectByIDSig.Signature, maxMatches: 3);
            if (compObjMatches.Count is >= 1 and <= 2)
            {
                for (var i = 0; i < compObjMatches.Count; i++)
                {
                    var candidate = compObjMatches[i];
                    if (candidate - 5 >= textStart && HasInt3Padding5(candidate - 5))
                    {
                        compObjByID = compObjByID == nint.Zero ? candidate : nint.Zero;
                    }
                }
            }

            var compByNodeMatches = FindAll(textSpan, textStart, GetComponentByNodeIDSig.Signature, maxMatches: 3);
            var compByNodeIDA = compByNodeMatches.Count is >= 1 and <= 2 ? compByNodeMatches[0] : nint.Zero;
            var compByNodeIDB = compByNodeMatches.Count == 2 ? compByNodeMatches[1] : nint.Zero;

            nint setTextResizeCall   = nint.Zero;
            nint setTextResizeTarget = nint.Zero;
            nint setTextGlobalScale  = nint.Zero;
            var setTextMatch = FindUnique(textSpan, textStart, SetTextResizeCallSig.Signature);
            if (setTextMatch != nint.Zero)
            {
                var callSite   = setTextMatch + 20;
                var callTarget = *(byte*)callSite == 0xE8 ? DecodeRipTarget(callSite, 1, 5) : nint.Zero;
                if (IsInModule(callTarget, moduleBase, moduleSize) &&
                    callTarget + 0x4C <= textStart + textLength)
                {
                    // sub_140664750+0x45: 44 8B 3D [disp32] (mov r15d, cs:dword_142AA82E0).
                    var scaleInsn = new ReadOnlySpan<byte>((void*)(callTarget + 0x45), 7);
                    if (scaleInsn[0] == 0x44 && scaleInsn[1] == 0x8B && scaleInsn[2] == 0x3D)
                    {
                        var scaleGlobal = DecodeRipTarget(callTarget + 0x45, 3, 7);
                        if (IsInModule(scaleGlobal, moduleBase, moduleSize))
                        {
                            setTextResizeCall   = callSite;
                            setTextResizeTarget = callTarget;
                            setTextGlobalScale  = scaleGlobal;
                        }
                    }
                }
            }

            var cullingClearMatch = FindUnique(textSpan, textStart, CullingClearCountSig.Signature);
            var cullingClearCountAddr = cullingClearMatch != nint.Zero && *(uint*)(cullingClearMatch + 1) == 0xA000U
                ? cullingClearMatch + 1
                : nint.Zero;

            var prepareSlotFn   = SafeAddress(() => (nint)RaptureHotbarModule.Addresses.PrepareSlotForRender.Value);
            var hotbarBarSite   = ResolveHiddenHotbarSite(textSpan, textStart, HiddenHotbarBarSig.Signature, prepareSlotFn);
            var hotbarCrossSite = ResolveHiddenHotbarSite(textSpan, textStart, HiddenHotbarCrossSig.Signature, prepareSlotFn);

            var waitForSingleObj = ResolveKernel32Export("WaitForSingleObject");
            var prepareArgSite   = ResolvePrepareWaitSite(
                SafeAddress(() => (nint)JobListArgArrayAndIndex.StaticVirtualTablePointer->Prepare),
                waitForSingleObj,
                textStart,
                textLength,
                moduleBase,
                moduleSize);
            var prepareNoArgSite = ResolvePrepareWaitSite(
                SafeAddress(() => (nint)JobListNoArg.StaticVirtualTablePointer->Prepare),
                waitForSingleObj,
                textStart,
                textLength,
                moduleBase,
                moduleSize);

            var claimPerItemOffset = (int)Marshal.OffsetOf<JobSystem>(nameof(JobSystem.ClaimPerItem));
            nint animHelpPerItem   = nint.Zero;
            nint animHelpBlocks    = nint.Zero;
            var sampleAnimAddr     = SafeAddress(() => (nint)SkeletonUpdater.Addresses.SampleAnimations.Value);
            if (sampleAnimAddr != nint.Zero)
            {
                TryDecodeClaimPerItemHelpCalls(
                    sampleAnimAddr,
                    0x200,
                    claimPerItemOffset,
                    textStart,
                    textLength,
                    out animHelpPerItem,
                    out animHelpBlocks);
            }

            var animSlopeIkCheck = ResolveSlopeIkCheckFunction(
                SafeAddress(() => (nint)Skeleton.Addresses.FinishAnimation.Value),
                (int)Marshal.OffsetOf<Skeleton>(nameof(Skeleton.SlopeIkModule)),
                textStart,
                textLength);

            var callbackJobsOffset = (int)Marshal.OffsetOf<CullingManager>(nameof(CullingManager.CallbackJobs));
            var cullingJobsOffset  = (int)Marshal.OffsetOf<CullingManager>(nameof(CullingManager.CullingJobs));
            TryResolveCullJoinHelpCalls(
                textSpan,
                textStart,
                textLength,
                BuildOffsetPattern("48 81 C1", callbackJobsOffset, "4C 8D 05 ?? ?? ?? ?? 45 0F B6 CC 48 8B D6 E8"),
                callOffset: 21,
                claimPerItemOffset,
                out var cellCullPerItem,
                out var cellCullBlock);
            TryResolveCullJoinHelpCalls(
                textSpan,
                textStart,
                textLength,
                BuildOffsetPattern("48 8D 8E", cullingJobsOffset, "41 B1 01 4C 8D 05 ?? ?? ?? ?? 48 8B D6 E8"),
                callOffset: 20,
                claimPerItemOffset,
                out var setupCullPerItem,
                out var setupCullBlock);

            var renderCmdMergeSort = ResolveRenderCommandMergeSort(
                SafeAddress(() => (nint)Context.Addresses.GatherCommands.Value),
                textStart,
                textLength);

            var allocPoolFreeVerified = VerifyAllocatorPoolFreeLayout(
                SafeAddress(() => (nint)AllocatorPool.StaticVirtualTablePointer->Free),
                textStart,
                textLength);

            return new(
                ModuleBase: moduleBase,
                ModuleSize: moduleSize,
                WakeAddress: wakeAddr,
                SetEventAddress: setEventAddr,
                WorkerWaitAddress: workerWaitAddr,
                BarrierCallAddress: barrierCallAddr,
                BarrierTargetAddress: barrierTargetAddr,
                QueueReadIdxAddress: queueReadAddr,
                QueueWriteIdxAddress: queueWriteAddr,
                QueueSlotsBaseAddress: queueSlotsAddr,
                RenderLoop1AAddress: loop1APatch,
                RenderLoop1BAddress: loop1BPatch,
                RenderLoop2Address: loop2Patch,
                RenderUnregExitAddress: unregExitSite,
                RenderListHeadAddress: listHead,
                RenderListLockAddress: listLock,
                TexLoop1Address: texLoop1,
                TexLoop2Address: texLoop2,
                Buf1ALoop1Address: buf1ALoop1,
                Buf1ALoop2Address: buf1ALoop2,
                Buf1BLoop1Address: buf1BLoop1,
                Buf1BLoop2Address: buf1BLoop2,
                Buf2Loop1Address: buf2Loop1,
                Buf2Loop2Address: buf2Loop2,
                CBufLoop1Address: cbufLoop1,
                FontMapEmplaceAddress: fontEmplace,
                FontMapDestroyAddress: fontDestroy,
                FontBucketLayoutVerified: fontBucketVerified,
                FontGlyphCallAddress: fontGlyphCall,
                FontGlyphTargetAddress: fontGlyphTarget,
                FontKerningAddress: fontKerning,
                AddonByIDAddress: addonByID,
                AddonByNameAAddress: addonByNameA,
                AddonByNameBAddress: addonByNameB,
                NodeByIDAddress: nodeByID,
                TextNodeByIDAddress: textNodeByID,
                ImageNodeByIDAddress: imageNodeByID,
                CompObjByIDAddress: compObjByID,
                CompByNodeIDAAddress: compByNodeIDA,
                CompByNodeIDBAddress: compByNodeIDB,
                SetTextResizeCallAddress: setTextResizeCall,
                SetTextResizeTargetAddress: setTextResizeTarget,
                SetTextGlobalScaleAddress: setTextGlobalScale,
                CullingClearCountAddress: cullingClearCountAddr,
                HiddenHotbarBarSite: hotbarBarSite,
                HiddenHotbarCrossSite: hotbarCrossSite,
                PrepareWaitArgArraySite: prepareArgSite,
                PrepareWaitNoArgSite: prepareNoArgSite,
                AnimHelpPerItemAddress: animHelpPerItem,
                AnimHelpBlocksAddress: animHelpBlocks,
                AnimSlopeIkCheckAddress: animSlopeIkCheck,
                CellCullBlockHelpAddress: cellCullBlock,
                CellCullPerItemHelpAddress: cellCullPerItem,
                SetupCullBlockHelpAddress: setupCullBlock,
                SetupCullPerItemHelpAddress: setupCullPerItem,
                RenderCommandMergeSortAddress: renderCmdMergeSort,
                AllocatorPoolFreeVerified: allocPoolFreeVerified);
        }

        private static ResolvedEngineLayout CreateEmpty(nint moduleBase, int moduleSize) =>
            new(
                moduleBase, moduleSize,
                nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, false,
                nint.Zero, nint.Zero,
                nint.Zero,
                nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, false);

        private static nint SafeAddress(Func<nint> getter)
        {
            try
            {
                return getter();
            }
            catch
            {
                return nint.Zero;
            }
        }

        private static nint ResolveKernel32Export(string exportName) =>
            NativeLibrary.TryLoad("kernel32.dll", out var kernel32) &&
            NativeLibrary.TryGetExport(kernel32, exportName, out var export)
                ? export
                : nint.Zero;

        private static bool IsInText(nint address, nint textStart, int textLength) =>
            address >= textStart && address < textStart + textLength;

        private static nint ResolveHiddenHotbarSite
        (
            ReadOnlySpan<byte> textSpan,
            nint               textStart,
            string             signature,
            nint               prepareSlotFn
        )
        {
            var site = FindUnique(textSpan, textStart, signature);
            if (site == nint.Zero || *(ushort*)site != 0x8D48 || *(ushort*)(site + 0x1E) != 0xC6FF)
            {
                return nint.Zero;
            }

            if (prepareSlotFn != nint.Zero && DecodeRipTarget(site + 0x19, 1, 5) != prepareSlotFn)
            {
                return nint.Zero;
            }

            return site;
        }

        private static nint ResolvePrepareWaitSite
        (
            nint prepareFn,
            nint waitForSingleObj,
            nint textStart,
            int  textLength,
            nint moduleBase,
            int  moduleSize
        )
        {
            if (prepareFn == nint.Zero || waitForSingleObj == nint.Zero ||
                !IsInText(prepareFn, textStart, textLength))
            {
                return nint.Zero;
            }

            var maxLen = Math.Min(0x48, (int)(textStart + textLength - prepareFn));
            if (maxLen < 0x20)
            {
                return nint.Zero;
            }

            var body = new ReadOnlySpan<byte>((void*)prepareFn, maxLen);
            var seenVirtualWait = false;
            for (var i = 0; i <= body.Length - 6; i++)
            {
                if (!seenVirtualWait)
                {
                    if (body[i] == 0xFF && body[i + 1] == 0x50 && body[i + 2] == 0x18)
                    {
                        seenVirtualWait = true;
                        i += 2;
                    }

                    continue;
                }

                if (body[i] == 0xFF && body[i + 1] == 0x15)
                {
                    var iatSlot = DecodeRipTarget(prepareFn + i, 2, 6);
                    if (IsInModule(iatSlot, moduleBase, moduleSize) && *(nint*)iatSlot == waitForSingleObj)
                    {
                        return prepareFn + i;
                    }
                }
            }

            return nint.Zero;
        }

        private static bool TryDecodeClaimPerItemHelpCalls
        (
            nint     fnAddr,
            int      scanWindow,
            int      claimPerItemOffset,
            nint     textStart,
            int      textLength,
            out nint perItemHelp,
            out nint blockHelp
        )
        {
            perItemHelp = nint.Zero;
            blockHelp   = nint.Zero;
            if (!IsInText(fnAddr, textStart, textLength))
            {
                return false;
            }

            var len = Math.Min(scanWindow, (int)(textStart + textLength - fnAddr));
            if (len < 0x20)
            {
                return false;
            }

            Span<byte> offBytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(offBytes, claimPerItemOffset);
            var body = new ReadOnlySpan<byte>((void*)fnAddr, len);

            for (var i = 4; i <= body.Length - 14; i++)
            {
                if (body[i] != 0x74 || body[i + 1] != 0x07 || body[i + 2] != 0xE8 ||
                    body[i + 7] != 0xEB || body[i + 8] != 0x05 || body[i + 9] != 0xE8)
                {
                    continue;
                }

                // Confirm the preceding CMP tests JobSystem.ClaimPerItem (4-byte LE field offset).
                var hasClaimOffset =
                    (i >= 4 && body.Slice(i - 4, 4).SequenceEqual(offBytes)) ||
                    (i >= 5 && body.Slice(i - 5, 4).SequenceEqual(offBytes));
                if (!hasClaimOffset)
                {
                    continue;
                }

                var first  = DecodeRipTarget(fnAddr + i + 2, 1, 5);
                var second = DecodeRipTarget(fnAddr + i + 9, 1, 5);
                if (IsInText(first, textStart, textLength) && IsInText(second, textStart, textLength))
                {
                    perItemHelp = first;
                    blockHelp   = second;
                    return true;
                }
            }

            return false;
        }

        private static nint ResolveSlopeIkCheckFunction
        (
            nint finishAnimAddr,
            int  slopeIkOffset,
            nint textStart,
            int  textLength
        )
        {
            if (!IsInText(finishAnimAddr, textStart, textLength))
            {
                return nint.Zero;
            }

            var len = Math.Min(0x50, (int)(textStart + textLength - finishAnimAddr));
            if (len < 0x30)
            {
                return nint.Zero;
            }

            Span<byte> offBytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(offBytes, slopeIkOffset);
            var body = new ReadOnlySpan<byte>((void*)finishAnimAddr, len);

            for (var i = 0; i <= body.Length - 18; i++)
            {
                if (body[i] == 0x48 && body[i + 1] == 0x8B && (body[i + 2] & 0xC0) == 0x80 &&
                    body.Slice(i + 3, 4).SequenceEqual(offBytes))
                {
                    for (var j = i + 7; j <= Math.Min(body.Length - 5, i + 20); j++)
                    {
                        if (body[j] != 0xE8)
                        {
                            continue;
                        }

                        var callee = DecodeRipTarget(finishAnimAddr + j, 1, 5);
                        if (IsInText(callee, textStart, textLength) &&
                            callee + SlopeIkCheckPrologue.Length <= textStart + textLength &&
                            new ReadOnlySpan<byte>((void*)callee, SlopeIkCheckPrologue.Length).SequenceEqual(SlopeIkCheckPrologue))
                        {
                            return callee;
                        }
                    }
                }
            }

            return nint.Zero;
        }

        private static string BuildOffsetPattern(string prefix, int offset, string suffix)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, offset);
            return $"{prefix} {bytes[0]:X2} {bytes[1]:X2} {bytes[2]:X2} {bytes[3]:X2} {suffix}";
        }

        private static void TryResolveCullJoinHelpCalls
        (
            ReadOnlySpan<byte> textSpan,
            nint               textStart,
            int                textLength,
            string             signature,
            int                callOffset,
            int                claimPerItemOffset,
            out nint           perItemHelp,
            out nint           blockHelp
        )
        {
            perItemHelp = nint.Zero;
            blockHelp   = nint.Zero;
            var match = FindUnique(textSpan, textStart, signature);
            if (match == nint.Zero)
            {
                return;
            }

            var joinFn = DecodeRipTarget(match + callOffset, 1, 5);
            TryDecodeClaimPerItemHelpCalls(
                joinFn,
                0x140,
                claimPerItemOffset,
                textStart,
                textLength,
                out perItemHelp,
                out blockHelp);
        }

        private static nint ResolveRenderCommandMergeSort(nint contextGatherAddr, nint textStart, int textLength)
        {
            if (!IsInText(contextGatherAddr, textStart, textLength))
            {
                return nint.Zero;
            }

            var len = Math.Min(0x200, (int)(textStart + textLength - contextGatherAddr));
            if (len < 0x160)
            {
                return nint.Zero;
            }

            var body = new ReadOnlySpan<byte>((void*)contextGatherAddr, len);
            if (body.Slice(0, 0x40).IndexOf(RenderCommandLayoutBytes) < 0)
            {
                return nint.Zero;
            }

            nint lastCallTarget = nint.Zero;
            var lastCallPos     = -1;
            for (var i = 0x80; i <= body.Length - 5; i++)
            {
                if (body[i] != 0xE8)
                {
                    continue;
                }

                var target = DecodeRipTarget(contextGatherAddr + i, 1, 5);
                if (!IsInText(target, textStart, textLength) || ((long)target & 0xFL) != 0L)
                {
                    continue;
                }

                if (lastCallTarget == target && i - lastCallPos is >= 5 and <= 0x28)
                {
                    return target;
                }

                lastCallTarget = target;
                lastCallPos    = i;
            }

            return nint.Zero;
        }

        private static bool VerifyAllocatorPoolFreeLayout(nint freeAddr, nint textStart, int textLength)
        {
            if (!IsInText(freeAddr, textStart, textLength))
            {
                return false;
            }

            var len = Math.Min(0x90, (int)(textStart + textLength - freeAddr));
            if (len < 0x70)
            {
                return false;
            }

            var body = new ReadOnlySpan<byte>((void*)freeAddr, len);
            Span<byte> lockOff   = stackalloc byte[4];
            Span<byte> chunksOff = stackalloc byte[4];
            Span<byte> countOff  = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(lockOff, (int)Marshal.OffsetOf<AllocatorPool>("Lock"));
            BinaryPrimitives.WriteInt32LittleEndian(chunksOff, (int)Marshal.OffsetOf<AllocatorPool>(nameof(AllocatorPool.Chunks)));
            BinaryPrimitives.WriteInt32LittleEndian(countOff, (int)Marshal.OffsetOf<AllocatorPool>(nameof(AllocatorPool.ChunkCount)));

            ReadOnlySpan<byte> pageMask      = [0x00, 0xFC, 0xFF, 0xFF];
            ReadOnlySpan<byte> chunkSize     = [0x00, 0x40, 0x00, 0x00];
            ReadOnlySpan<byte> pageIdxRead   = [0x41, 0x8B, 0x40, 0x1C];
            ReadOnlySpan<byte> chunkBlockOff = [0x48, 0x8B, 0x54, 0xC8, 0x10];

            return body.IndexOf(lockOff) >= 0 &&
                   body.IndexOf(chunksOff) >= 0 &&
                   body.IndexOf(countOff) >= 0 &&
                   body.IndexOf(pageMask) >= 0 &&
                   body.IndexOf(chunkSize) >= 0 &&
                   body.IndexOf(pageIdxRead) >= 0 &&
                   body.IndexOf(chunkBlockOff) >= 0;
        }

        private static bool HasInt3Padding5(nint padAddr)
        {
            var span = new ReadOnlySpan<byte>((void*)padAddr, 5);
            return span[0] == 0xCC && span[1] == 0xCC && span[2] == 0xCC && span[3] == 0xCC && span[4] == 0xCC;
        }

        private static nint ResolveSetEvent(nint wakeAddr)
        {
            if (wakeAddr == nint.Zero)
            {
                return nint.Zero;
            }

            var bytes = new ReadOnlySpan<byte>((void*)wakeAddr, 0x66);
            for (var i = 0x38; i < bytes.Length - 6; i++)
            {
                if (bytes[i] == 0xFF && bytes[i + 1] == 0x15)
                {
                    var iatSlot = DecodeRipTarget(wakeAddr + i, 2, 6);
                    if (iatSlot != nint.Zero)
                    {
                        var fn = *(nint*)iatSlot;
                        if (fn != nint.Zero)
                        {
                            return fn;
                        }
                    }
                }
            }

            if (NativeLibrary.TryLoad("kernel32.dll", out var kernel32) &&
                NativeLibrary.TryGetExport(kernel32, "SetEvent", out var export))
            {
                return export;
            }

            return nint.Zero;
        }

        private static void DecodeWorkerQueueGlobals
        (
            nint     workerWaitAddr,
            nint     moduleBase,
            int      moduleSize,
            out nint readIdxAddr,
            out nint writeIdxAddr,
            out nint slotsBaseAddr
        )
        {
            readIdxAddr   = nint.Zero;
            writeIdxAddr  = nint.Zero;
            slotsBaseAddr = nint.Zero;

            var after = new ReadOnlySpan<byte>((void*)(workerWaitAddr + 0x31), 16);
            if (after[0] == 0x8B && after[1] == 0x0D && after[6] == 0x3B && after[7] == 0x0D)
            {
                var rAddr = DecodeRipTarget(workerWaitAddr + 0x31, 2, 6);
                var wAddr = DecodeRipTarget(workerWaitAddr + 0x37, 2, 6);
                if (IsInModule(rAddr, moduleBase, moduleSize) &&
                    IsInModule(wAddr, moduleBase, moduleSize) &&
                    rAddr - wAddr == 4)
                {
                    readIdxAddr  = rAddr;
                    writeIdxAddr = wAddr;
                }
            }

            var before = new ReadOnlySpan<byte>((void*)(workerWaitAddr - 0x24), 0x24);
            for (var i = before.Length - 7; i >= 0; i--)
            {
                if (before[i] == 0x4C && before[i + 1] == 0x8D && before[i + 2] == 0x3D)
                {
                    var slots = DecodeRipTarget(workerWaitAddr - 0x24 + i, 3, 7);
                    if (IsInModule(slots, moduleBase, moduleSize) &&
                        writeIdxAddr != nint.Zero &&
                        slots > writeIdxAddr &&
                        slots - writeIdxAddr < 0x100)
                    {
                        slotsBaseAddr = slots;
                        break;
                    }
                }
            }
        }

        private static nint DecodeRipTarget(nint insnAddr, int dispOffset, int insnLength)
        {
            var disp = BinaryPrimitives.ReadInt32LittleEndian(new ReadOnlySpan<byte>((void*)(insnAddr + dispOffset), 4));
            return insnAddr + insnLength + disp;
        }

        private static bool IsInModule(nint address, nint moduleBase, int moduleSize) =>
            address > moduleBase && address < moduleBase + moduleSize;

        private static bool TryGetTextBounds(nint moduleBase, int moduleSize, out nint textStart, out int textLength)
        {
            textStart  = nint.Zero;
            textLength = 0;

            var data = new ReadOnlySpan<byte>((void*)moduleBase, moduleSize);
            if (BinaryPrimitives.ReadUInt16LittleEndian(data) != 0x5A4D)
            {
                return false;
            }

            var peOffset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0x3C, 4));
            if (peOffset < 0x40 || peOffset + 0x108 > data.Length ||
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(peOffset, 4)) != 0x00004550U)
            {
                return false;
            }

            var sectionCount  = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(peOffset + 6, 2));
            var optHeaderSize = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(peOffset + 20, 2));
            var secTable      = peOffset + 24 + optHeaderSize;
            if (secTable + sectionCount * 40 > data.Length)
            {
                return false;
            }

            for (var i = 0; i < sectionCount; i++)
            {
                var off  = secTable + i * 40;
                var name = data.Slice(off, 8);
                if (name[0] == (byte)'.' && name[1] == (byte)'t' && name[2] == (byte)'e' &&
                    name[3] == (byte)'x' && name[4] == (byte)'t' && name[5] == 0)
                {
                    var vsize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 8, 4));
                    var vaddr = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 12, 4));
                    var rsize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 16, 4));
                    var len   = Math.Min(vsize > 0 ? vsize : rsize, Math.Max(0, moduleSize - vaddr));
                    if (vaddr > 0 && len > 0)
                    {
                        textStart  = moduleBase + vaddr;
                        textLength = len;
                        return true;
                    }
                }
            }

            return false;
        }

        private static nint FindUnique(ReadOnlySpan<byte> text, nint textStart, string pattern)
        {
            var matches = FindAll(text, textStart, pattern, maxMatches: 2);
            return matches.Count == 1 ? matches[0] : nint.Zero;
        }

        private static List<nint> FindAll(ReadOnlySpan<byte> text, nint textStart, string pattern, int maxMatches)
        {
            var results = new List<nint>(maxMatches);
            var tokens  = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var values  = new byte[tokens.Length];
            var masks   = new byte[tokens.Length];
            var anchor  = -1;

            for (var i = 0; i < tokens.Length; i++)
            {
                if (tokens[i] is "??" or "?")
                {
                    masks[i] = 0;
                }
                else
                {
                    values[i] = Convert.ToByte(tokens[i], 16);
                    masks[i]  = 1;
                    if (anchor < 0)
                    {
                        anchor = i;
                    }
                }
            }

            if (anchor < 0 || text.Length < tokens.Length)
            {
                return results;
            }

            var anchorByte = values[anchor];
            var patLen     = tokens.Length;
            var limit      = text.Length - patLen;
            var cursor     = anchor;

            while (cursor <= limit + anchor)
            {
                var rel = text[cursor..].IndexOf(anchorByte);
                if (rel < 0)
                {
                    break;
                }

                var hit   = cursor + rel;
                var start = hit - anchor;
                if (start >= 0 && start <= limit)
                {
                    var matched = true;
                    for (var j = 0; j < patLen; j++)
                    {
                        if (masks[j] != 0 && text[start + j] != values[j])
                        {
                            matched = false;
                            break;
                        }
                    }

                    if (matched)
                    {
                        results.Add(textStart + start);
                        if (results.Count >= maxMatches)
                        {
                            break;
                        }
                    }
                }

                cursor = hit + 1;
            }

            return results;
        }
    }
}
