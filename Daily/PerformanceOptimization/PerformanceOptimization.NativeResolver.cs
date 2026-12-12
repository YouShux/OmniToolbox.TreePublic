using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
        bool FontBucketLayoutVerified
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
                FontBucketLayoutVerified: fontBucketVerified);
        }

        private static ResolvedEngineLayout CreateEmpty(nint moduleBase, int moduleSize) =>
            new(
                moduleBase, moduleSize,
                nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero, nint.Zero,
                nint.Zero, nint.Zero, false);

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
