using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.File;
using FFXIVClientStructs.FFXIV.Client.System.Resource;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools;
using OmenTools.Interop.Game.Models;
using ClientFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;
using FileMode = FFXIVClientStructs.FFXIV.Client.System.File.FileMode;
using LuminaCRC32 = Lumina.Misc.Crc32;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class HighResolutionUI
{
    internal readonly record struct RedirectedFontEntry
    (
        string WindowsPath,
        string RootedPath,
        nint   RootedPathUTF8,
        uint   RootedPathHash,
        ulong  TextureCRC64
    );

    internal sealed class FontRedirectRegistry : IDisposable
    {
        private static readonly IReadOnlyDictionary<string, RedirectedFontEntry> EmptyRoutes =
            new Dictionary<string, RedirectedFontEntry>(StringComparer.OrdinalIgnoreCase);

        private readonly Lock                                               allocationGate       = new();
        private readonly ConcurrentDictionary<string, RedirectedFontEntry>  sessionByRootedPath  = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<ulong, byte>                  sessionTextureCRC64s = [];
        private readonly ConcurrentDictionary<string, byte>                 servedPackIDs        = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte>                 deferredRemovals     = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<nint>                              allocatedPointers    = [];

        private IReadOnlyDictionary<string, RedirectedFontEntry> activeByGamePath = EmptyRoutes;
        private int                                              disposed;

        public int ActiveCount => Volatile.Read(ref activeByGamePath).Count;

        public int Activate(string packID, IReadOnlyDictionary<string, string> localRoutes)
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return 0;
            }

            var nextActive = new Dictionary<string, RedirectedFontEntry>(localRoutes.Count, StringComparer.OrdinalIgnoreCase);
            lock (allocationGate)
            {
                if (Volatile.Read(ref disposed) != 0)
                {
                    return 0;
                }

                foreach (var (gamePath, windowsPath) in localRoutes)
                {
                    var rootedPath = windowsPath.Replace('\\', '/');
                    if (!FontPackFiles.FitsDescriptor(rootedPath))
                    {
                        continue;
                    }

                    var isTexture = gamePath.EndsWith(".tex", StringComparison.OrdinalIgnoreCase);
                    if (!sessionByRootedPath.TryGetValue(rootedPath, out var entry))
                    {
                        var utf8 = Encoding.UTF8.GetBytes(rootedPath);
                        var ptr = Marshal.AllocHGlobal(utf8.Length + 1);
                        Marshal.Copy(utf8, 0, ptr, utf8.Length);
                        Marshal.WriteByte(ptr, utf8.Length, 0);
                        allocatedPointers.Enqueue(ptr);

                        entry = new(
                            windowsPath,
                            rootedPath,
                            ptr,
                            ComputePathHash(rootedPath),
                            isTexture ? ComputeFileCRC64(rootedPath) : 0UL);
                        sessionByRootedPath[rootedPath] = entry;
                    }

                    nextActive[gamePath] = entry;
                    if (isTexture && entry.TextureCRC64 != 0UL)
                    {
                        sessionTextureCRC64s.TryAdd(entry.TextureCRC64, 0);
                    }
                }

                if (!string.IsNullOrEmpty(packID))
                {
                    servedPackIDs.TryAdd(packID, 0);
                }

                // 先将路径缓冲追加写入会话表，再原子发布活动路由，避免异步文件线程读取已释放指针。
                Interlocked.Exchange(ref activeByGamePath, nextActive);
            }

            return nextActive.Count;
        }

        public void ClearActiveRoutes() =>
            Interlocked.Exchange(ref activeByGamePath, EmptyRoutes);

        public bool TryRedirect(ref byte* path, bool isPartialRead, out uint redirectedHash)
        {
            redirectedHash = 0U;
            if (path == null || isPartialRead || Volatile.Read(ref disposed) != 0)
            {
                return false;
            }

            var active = Volatile.Read(ref activeByGamePath);
            if (active.Count == 0)
            {
                return false;
            }

            var span = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(path);
            if (span.IsEmpty)
            {
                return false;
            }

            var gamePath = Encoding.UTF8.GetString(span);
            if (!active.TryGetValue(gamePath, out var entry))
            {
                return false;
            }

            path           = (byte*)entry.RootedPathUTF8;
            redirectedHash = entry.RootedPathHash;
            return true;
        }

        public bool TryResolveLocalPath(ResourceHandle* handle, out RedirectedFontEntry entry)
        {
            entry = default;
            if (handle == null || Volatile.Read(ref disposed) != 0)
            {
                return false;
            }

            var bytes = handle->FileName.AsSpan();
            if (bytes.IsEmpty)
            {
                return false;
            }

            var handlePath = Encoding.UTF8.GetString(bytes).TrimEnd('\0');
            return handlePath.Length > 0 && sessionByRootedPath.TryGetValue(handlePath, out entry);
        }

        public bool ContainsTexture(ulong crc64) =>
            crc64 != 0UL && Volatile.Read(ref disposed) == 0 && sessionTextureCRC64s.ContainsKey(crc64);

        public bool WasPackServed(string packID) =>
            !string.IsNullOrEmpty(packID) && servedPackIDs.ContainsKey(packID);

        public void MarkPackServed(string packID)
        {
            if (!string.IsNullOrEmpty(packID))
            {
                servedPackIDs.TryAdd(packID, 0);
            }
        }

        public void DeferPackRemoval(string packID)
        {
            if (!string.IsNullOrEmpty(packID))
            {
                deferredRemovals.TryAdd(packID, 0);
            }
        }

        public bool IsPendingRemoval(string packID) =>
            !string.IsNullOrEmpty(packID) && deferredRemovals.ContainsKey(packID);

        public string[] DrainDeferredRemovals()
        {
            var keys = deferredRemovals.Keys.ToArray();
            foreach (var key in keys)
            {
                deferredRemovals.TryRemove(key, out _);
            }

            return keys;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            ClearActiveRoutes();
            lock (allocationGate)
            {
                while (allocatedPointers.TryDequeue(out var ptr))
                {
                    Marshal.FreeHGlobal(ptr);
                }

                sessionByRootedPath.Clear();
                sessionTextureCRC64s.Clear();
            }
        }

        private static uint ComputePathHash(string path) =>
            LuminaCRC32.Get(Encoding.UTF8.GetBytes(ASCIILower(path)));

        private static ulong ComputeFileCRC64(string rootedPath)
        {
            var lower = ASCIILower(rootedPath);
            var slash = lower.LastIndexOf('/');
            if (slash < 0)
            {
                return LuminaCRC32.Get(Encoding.UTF8.GetBytes(lower));
            }

            var folder = LuminaCRC32.Get(Encoding.UTF8.GetBytes(lower[..slash]));
            var file = LuminaCRC32.Get(Encoding.UTF8.GetBytes(lower[(slash + 1)..]));
            return ((ulong)folder << 32) | file;
        }

        private static string ASCIILower(string path) =>
            string.Create(path.Length, path, static (dst, src) =>
            {
                for (var index = 0; index < src.Length; index++)
                {
                    var ch = src[index];
                    dst[index] = ch is >= 'A' and <= 'Z' ? (char)(ch + ('a' - 'A')) : ch;
                }
            });
    }

    internal sealed class FontLoaderService : IDisposable
    {
        private const int  FONT_RELOAD_VTABLE_INDEX     = 43;
        private const int  LOCAL_FILE_INTERFACE_QWORDS  = 6;
        private const int  LOD_CONFIG_VALUE_OFFSET      = 0x0E;
        private const int    CN_ATK_FONT_STRIDE             = 0x1A8;
        private const int    CN_ATK_FONT_STATE_OFFSET       = 0x19C;
        private const int    CN_ATK_FONT_TEX_COUNT_OFFSET   = 0x1A0;
        private const int    CN_ATK_FONT_FLAGS_OFFSET       = 0x1A2;
        private const int    GLOBAL_ATK_FONT_STRIDE         = 0xF8;
        private const int    GLOBAL_ATK_FONT_STATE_OFFSET   = 0xEC;
        private const int    GLOBAL_ATK_FONT_FLAGS_OFFSET   = 0xF2;
        private const int    GFD_FONT_STATE_OFFSET          = 0x28;
        private const int    FONT_LOAD_STATE_READY          = 2;
        private const int    FONT_LOAD_STATE_FAILED         = 3;
        private const ushort CN_GAME_1X_ATLAS_COUNT         = 7;
        private const ushort CN_LOBBY_1X_ATLAS_COUNT        = 2;
        private const byte   FONT_FLAG_REQUESTED            = 0x01;
        private const byte   FONT_FLAGS_LOADED_MASK         = 0x03;
        private const byte   TEXTURE_LOAD_SUCCESS           = 1;

        // TextureOnLoad、LodConfig 与 CheckFileState 优先经 FFXIVClientStructs 虚表与指令结构自动解析；CompSig 仅作兜底。
        private static readonly CompSig ReadFileSignature = new(
            "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 55 41 56 41 57 48 81 EC ?? ?? ?? ?? " +
            "48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 63 42");
        private static readonly CompSig CheckFileStateSignature = new(
            "E8 ?? ?? ?? ?? 48 85 C0 74 ?? 4C 8B C8 44 0F B6 C5");
        private static readonly CompSig TextureOnLoadSignature = new(
            "40 53 55 41 54 41 55 41 56 41 57 48 81 EC ?? ?? ?? ?? 48 8B D9");
        private static readonly CompSig LoadTexFileLocalSignature = new(
            "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 41 56 48 83 EC ?? 49 8B E8 44 88 4C 24");
        private static readonly CompSig UpdateTexCategorySignature = new(
            "0F B7 41 ?? FF C8");
        private static readonly CompSig LodConfigSignature = new(
            "48 8B 05 ?? ?? ?? ?? B3");

        private static readonly string[] PenumbraIPCNames =
        [
            "Penumbra.ResolvePlayerPath",
            "Penumbra.ResolveDefaultPath"
        ];

        private static readonly string[] PenumbraProbePaths =
        [
            "common/font/chnaxis_180.fdt",
            "common/font/axis_18.fdt"
        ];

        private delegate ResourceHandle* GetResourceSyncDelegate
        (
            ResourceManager*       resourceManager,
            ResourceCategory*      category,
            uint*                  type,
            uint*                  hash,
            byte*                  path,
            GetResourceParameters* parameters,
            void*                  unkDebugPtr,
            uint                   unkDebugInt
        );
        private Hook<GetResourceSyncDelegate>? GetResourceSyncHook;

        private delegate ResourceHandle* GetResourceAsyncDelegate
        (
            ResourceManager*                   resourceManager,
            ResourceCategory*                  category,
            uint*                              type,
            uint*                              hash,
            byte*                              path,
            GetResourceParameters*             parameters,
            [MarshalAs(UnmanagedType.U1)] bool hasHandleLock,
            void*                              unkDebugPtr,
            uint                               unkDebugInt
        );
        private Hook<GetResourceAsyncDelegate>? GetResourceAsyncHook;

        private delegate byte ReadFileDelegate
        (
            FileThread*                        fileThread,
            FileDescriptor*                    descriptor,
            int                                priority,
            [MarshalAs(UnmanagedType.U1)] bool isSync
        );
        private Hook<FileThread.Delegates.DoFileJob>? DoFileJobHook;
        private ReadFileDelegate?                     ReadFileFunction;

        private delegate nint CheckFileStateDelegate(nint service, ulong crc64);
        private Hook<CheckFileStateDelegate>? CheckFileStateHook;

        private delegate byte TextureOnLoadDelegate
        (
            TextureResourceHandle* handle,
            FileDescriptor*        descriptor,
            byte                   unknown
        );
        private delegate byte LoadTexFileLocalDelegate
        (
            TextureResourceHandle* handle,
            int                    levelOfDetail,
            FileDescriptor*        descriptor,
            byte                   unknown
        );
        private delegate void UpdateTexCategoryDelegate(TextureResourceHandle* handle);
        private Hook<TextureOnLoadDelegate>? TextureOnLoadHook;
        private LoadTexFileLocalDelegate?    LoadTexFileLocalFunction;
        private UpdateTexCategoryDelegate?   UpdateTexCategoryFunction;
        private nint                         LodConfigAddress;

        [StructLayout(LayoutKind.Explicit)]
        private struct GetResourceParameters
        {
            [FieldOffset(0x14)] public uint SegmentLength;
        }

        private readonly FontPackStore        store;
        private readonly Action               beforeFontReload;
        private readonly Action               onFontReloadDispatched;
        private readonly Action               onFontReloadFailed;
        private readonly FontRedirectRegistry registry               = new();
        private readonly ThreadLocal<bool>    textureFailedOnPurpose = new(static () => false);

        private string   appliedPackID = string.Empty;
        private int      appliedRouteCount;
        private bool     appliedHighResChineseTable;
        private bool     initialChineseTableWasHighRes;
        private int      reloadingFlag;
        private bool     watchingPenumbra;
        private DateTime nextPenumbraCheckUTC;
        private DateTime penumbraWatchUntilUTC;
        private bool     disposed;

        public string AppliedPackID     => appliedPackID;
        public int    AppliedRouteCount => appliedRouteCount;
        public bool   IsReloading       => Volatile.Read(ref reloadingFlag) != 0;
        public bool   PenumbraConflict  { get; private set; }

        public FontLoaderService
        (
            FontPackStore store,
            Action        beforeFontReload,
            Action        onFontReloadDispatched,
            Action        onFontReloadFailed
        )
        {
            this.store                  = store;
            this.beforeFontReload       = beforeFontReload;
            this.onFontReloadDispatched = onFontReloadDispatched;
            this.onFontReloadFailed     = onFontReloadFailed;
        }

        public void SyncLiveStartupState(bool initialScaleWas2x, bool hadSaved1xUIAssetType)
        {
            var isChineseArch = FontPackFiles.IsChineseFontArchitecture();
            initialChineseTableWasHighRes = isChineseArch && initialScaleWas2x && !hadSaved1xUIAssetType;

            var stage = AtkStage.Instance();
            var fontMgr = stage == null ? null : (byte*)stage->AtkFontManager;
            if (TryInspectLiveFontState(fontMgr, store.RootDirectory, isChineseArch, out var liveHighRes, out var livePackID))
            {
                appliedHighResChineseTable = isChineseArch && liveHighRes;
                appliedPackID              = livePackID;
                registry.MarkPackServed(livePackID);
            }
            else
            {
                appliedHighResChineseTable = initialChineseTableWasHighRes;
                appliedPackID              = string.Empty;
            }
        }

        public bool WasPackServedInSession(string packID) => registry.WasPackServed(packID);

        public bool IsPendingRemoval(string packID) => registry.IsPendingRemoval(packID);

        public void DeferPackRemoval(string packID) => registry.DeferPackRemoval(packID);

        public static bool AreNativeFontsReady()
        {
            var stage = AtkStage.Instance();
            var fontMgr = stage == null ? null : (byte*)stage->AtkFontManager;
            return AreNativeFontsReadyCore(fontMgr, FontPackFiles.IsChineseFontArchitecture());
        }

        internal static bool AreNativeFontsReadyCore(byte* fontMgr, bool isChineseArch)
        {
            if (fontMgr == null)
            {
                return false;
            }

            var typedFontMgr = (AtkFontManager*)fontMgr;
            if (typedFontMgr->SetupState != FONT_LOAD_STATE_READY)
            {
                return false;
            }

            var fontsBase = (byte*)typedFontMgr->Fonts;
            if (fontsBase == null)
            {
                return false;
            }

            var stride = isChineseArch ? CN_ATK_FONT_STRIDE : GLOBAL_ATK_FONT_STRIDE;
            var stateOffset = isChineseArch ? CN_ATK_FONT_STATE_OFFSET : GLOBAL_ATK_FONT_STATE_OFFSET;
            var flagsOffset = isChineseArch ? CN_ATK_FONT_FLAGS_OFFSET : GLOBAL_ATK_FONT_FLAGS_OFFSET;
            var count = typedFontMgr->FontCount;

            for (ushort index = 0; index < count; index++)
            {
                var slot = fontsBase + index * stride;
                var flags = *(slot + flagsOffset);
                if ((flags & FONT_FLAG_REQUESTED) != 0 &&
                    (*(int*)(slot + stateOffset) != FONT_LOAD_STATE_READY ||
                     (flags & FONT_FLAGS_LOADED_MASK) != FONT_FLAGS_LOADED_MASK))
                {
                    return false;
                }
            }

            var gfd = (byte*)typedFontMgr->Gfd;
            return gfd != null && *(int*)(gfd + GFD_FONT_STATE_OFFSET) == FONT_LOAD_STATE_READY;
        }

        internal static bool TryInspectLiveFontState
        (
            byte*      fontMgr,
            string     fontsRootDirectory,
            bool       isChineseArch,
            out bool   isHighResChineseLoaded,
            out string loadedPackID
        )
        {
            isHighResChineseLoaded = false;
            loadedPackID           = string.Empty;
            if (!AreNativeFontsReadyCore(fontMgr, isChineseArch))
            {
                return false;
            }

            var typedFontMgr = (AtkFontManager*)fontMgr;
            if (typedFontMgr->FontCount == 0)
            {
                return false;
            }

            var fontsBase = (byte*)typedFontMgr->Fonts;
            var firstHandle = *(TextureResourceHandle**)fontsBase;
            var firstPath = string.Empty;
            if (firstHandle != null)
            {
                var rawBytes = firstHandle->ResourceHandle.FileName.AsSpan();
                if (!rawBytes.IsEmpty)
                {
                    firstPath = Encoding.UTF8.GetString(rawBytes).TrimEnd('\0');
                }
            }

            if (isChineseArch)
            {
                var texCount = *(ushort*)(fontsBase + CN_ATK_FONT_TEX_COUNT_OFFSET);
                var isLobbyFont = firstPath.Contains("font_lobby", StringComparison.OrdinalIgnoreCase);
                isHighResChineseLoaded = isLobbyFont
                    ? texCount > CN_LOBBY_1X_ATLAS_COUNT
                    : texCount > CN_GAME_1X_ATLAS_COUNT;
            }

            if (firstPath.Length > 0 && !string.IsNullOrWhiteSpace(fontsRootDirectory))
            {
                var normalizedRoot = Path.GetFullPath(fontsRootDirectory).Replace('\\', '/').TrimEnd('/') + "/";
                var normalizedPath = firstPath.Replace('\\', '/');
                if (normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                {
                    var remainder = normalizedPath.AsSpan(normalizedRoot.Length);
                    var slashIndex = remainder.IndexOf('/');
                    if (slashIndex > 0)
                    {
                        loadedPackID = remainder[..slashIndex].ToString();
                    }
                }
            }

            return true;
        }

        public bool HasAnyFontSlotFailed()
        {
            var stage = AtkStage.Instance();
            if (stage == null || stage->AtkFontManager == null)
            {
                return false;
            }

            var fontMgr = stage->AtkFontManager;
            var fontsBase = (byte*)fontMgr->Fonts;
            if (fontsBase != null)
            {
                // 国服 AtkFont 将纹理槽扩充至 21 个，单槽步长为 0x1A8（国际服为 0xF8）。
                var isChineseArch = FontPackFiles.IsChineseFontArchitecture();
                var stride = isChineseArch ? CN_ATK_FONT_STRIDE : GLOBAL_ATK_FONT_STRIDE;
                var stateOffset = isChineseArch ? CN_ATK_FONT_STATE_OFFSET : GLOBAL_ATK_FONT_STATE_OFFSET;
                var flagsOffset = isChineseArch ? CN_ATK_FONT_FLAGS_OFFSET : GLOBAL_ATK_FONT_FLAGS_OFFSET;
                var count = fontMgr->FontCount;

                for (ushort index = 0; index < count; index++)
                {
                    var slot = fontsBase + index * stride;
                    if ((*(slot + flagsOffset) & FONT_FLAG_REQUESTED) != 0 &&
                        *(int*)(slot + stateOffset) == FONT_LOAD_STATE_FAILED)
                    {
                        return true;
                    }
                }
            }

            var gfd = (byte*)fontMgr->Gfd;
            return gfd != null && *(int*)(gfd + GFD_FONT_STATE_OFFSET) == FONT_LOAD_STATE_FAILED;
        }

        public bool RollbackFailedCustomFont(bool useHighResChineseTable, bool keepDefaultScale2x)
        {
            if (disposed)
            {
                return false;
            }

            registry.ClearActiveRoutes();
            appliedPackID              = string.Empty;
            appliedRouteCount          = 0;
            appliedHighResChineseTable = useHighResChineseTable;
            watchingPenumbra           = false;
            return ReloadGameFonts(useHighResChineseTable, keepDefaultScale2x);
        }

        public void TickPenumbraWatch(DateTime nowUTC, bool useHighResChineseTable)
        {
            if (disposed || !watchingPenumbra || nowUTC < nextPenumbraCheckUTC)
            {
                return;
            }

            nextPenumbraCheckUTC = nowUTC.AddSeconds(2d);
            if (!IsPenumbraIPCReady() && nowUTC < penumbraWatchUntilUTC)
            {
                return;
            }

            watchingPenumbra = false;
            if (!DoesPenumbraSupplyFonts())
            {
                PenumbraConflict = false;
                return;
            }

            PenumbraConflict = true;
            if (appliedPackID.Length > 0)
            {
                registry.ClearActiveRoutes();
                appliedPackID     = string.Empty;
                appliedRouteCount = 0;
                ReloadGameFonts(useHighResChineseTable, keepDefaultScale2x: true);
            }
        }

        public string ApplyConfiguration
        (
            bool                                    enableCustomFont,
            string                                  selectedPackID,
            bool                                    useHighResChineseTable,
            bool                                    keepDefaultScale2x,
            bool                                    triggerReload,
            Func<FontPackErrorKind, string, string> formatError,
            out bool                                reloadTriggered
        )
        {
            reloadTriggered = false;
            if (disposed)
            {
                return string.Empty;
            }

            var isChineseArch = FontPackFiles.IsChineseFontArchitecture();
            var desiredPackID = enableCustomFont ? selectedPackID.Trim() : string.Empty;

            if (desiredPackID.Length > 0 && DoesPenumbraSupplyFonts())
            {
                PenumbraConflict = true;
                desiredPackID    = string.Empty;
            }
            else if (desiredPackID.Length > 0)
            {
                PenumbraConflict = false;
            }

            if (desiredPackID.Length == 0)
            {
                var hadCustomPack = appliedPackID.Length > 0 || registry.ActiveCount > 0;
                registry.ClearActiveRoutes();
                appliedPackID     = string.Empty;
                appliedRouteCount = 0;

                var tableChanged = isChineseArch && appliedHighResChineseTable != useHighResChineseTable;
                if (triggerReload && (hadCustomPack || tableChanged))
                {
                    appliedHighResChineseTable = useHighResChineseTable;
                    reloadTriggered            = ReloadGameFonts(useHighResChineseTable, keepDefaultScale2x);
                }

                return string.Empty;
            }

            var rawRoutes = store.ReadLocalRoutes(desiredPackID, isChineseArch);
            if (!store.ValidateInstalledRoutes(rawRoutes, isChineseArch, out var errorKind))
            {
                registry.ClearActiveRoutes();
                appliedPackID     = string.Empty;
                appliedRouteCount = 0;
                return formatError(errorKind, desiredPackID);
            }

            if (!EnsureHooksInstalled(out var hookError))
            {
                registry.ClearActiveRoutes();
                appliedPackID     = string.Empty;
                appliedRouteCount = 0;
                return hookError;
            }

            var expandedRoutes = FontPackFiles.ExpandRedirectRoutes(rawRoutes, isChineseArch);
            var previousPackID = appliedPackID;
            var cnTableChanged = isChineseArch && appliedHighResChineseTable != useHighResChineseTable;

            appliedRouteCount          = registry.Activate(desiredPackID, expandedRoutes);
            var packChanged            = !string.Equals(previousPackID, desiredPackID, StringComparison.OrdinalIgnoreCase) ||
                                         appliedRouteCount == 0;
            appliedPackID              = desiredPackID;
            appliedHighResChineseTable = useHighResChineseTable;
            watchingPenumbra           = true;
            nextPenumbraCheckUTC       = DateTime.UtcNow.AddSeconds(2d);
            penumbraWatchUntilUTC      = DateTime.UtcNow.AddSeconds(30d);

            if (triggerReload && (packChanged || cnTableChanged))
            {
                reloadTriggered = ReloadGameFonts(useHighResChineseTable, keepDefaultScale2x);
            }

            return string.Empty;
        }

        public bool Deactivate(bool triggerVanillaReload)
        {
            var hadCustomPack = appliedPackID.Length > 0 || registry.ActiveCount > 0;
            var changedChineseTable = FontPackFiles.IsChineseFontArchitecture() &&
                                      appliedHighResChineseTable != initialChineseTableWasHighRes;

            registry.ClearActiveRoutes();
            appliedPackID              = string.Empty;
            appliedRouteCount          = 0;
            appliedHighResChineseTable = initialChineseTableWasHighRes;
            watchingPenumbra           = false;

            if (triggerVanillaReload && (hadCustomPack || changedChineseTable) && !DoesPenumbraSupplyFonts())
            {
                return ReloadGameFonts(
                    useHighResChineseTable: initialChineseTableWasHighRes,
                    keepDefaultScale2x: initialChineseTableWasHighRes);
            }

            return false;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            registry.ClearActiveRoutes();
            DisposeHooks();
            registry.Dispose();

            foreach (var deferredID in registry.DrainDeferredRemovals())
            {
                store.DeletePack(deferredID);
            }

            textureFailedOnPurpose.Dispose();
        }

        private bool ReloadGameFonts(bool useHighResChineseTable, bool keepDefaultScale2x)
        {
            if (disposed ||
                DalamudServices.Framework.IsFrameworkUnloading ||
                Interlocked.CompareExchange(ref reloadingFlag, 1, 0) != 0)
            {
                return false;
            }

            try
            {
                var framework = ClientFramework.Instance();
                var uiModule = framework == null ? null : framework->GetUIModule();
                var raptureAtk = uiModule == null ? null : uiModule->GetRaptureAtkModule();
                var stage = AtkStage.Instance();
                if (raptureAtk == null ||
                    stage == null ||
                    stage->AtkFontManager == null ||
                    stage->AtkFontManager->Fonts == null ||
                    raptureAtk->AtkModule.VirtualTable == null)
                {
                    return false;
                }

                // 须在 UnloadFonts 释放旧 .fdt 缓冲区之前清空全部 FontCache 与 FontRenderer 缓存，
                // 防止热重载卸载或字库切换期间渲染悬空 FdtGlyphEntry* 触发 0xC0000005。
                beforeFontReload();

                var isChineseArch = FontPackFiles.IsChineseFontArchitecture();
                var prevScale = raptureAtk->AtkModule.AtkTextureResourceManager.DefaultTextureScale;
                if (isChineseArch)
                {
                    // 国服 AtkModule 虚函数 43 按 DefaultTextureScale 同步选择字库表：
                    // != 1 时启用 20 张图集槽位与 ChnAXIS_360.fdt，避免 >7 张图集的字体包越界或大号文本退化为 18px。
                    raptureAtk->AtkModule.AtkTextureResourceManager.DefaultTextureScale =
                        useHighResChineseTable ? TEXTURE_SCALE_2X : TEXTURE_SCALE_1X;
                }

                try
                {
                    var lobbyFlag = DalamudServices.ClientState.IsLoggedIn ? (byte)0 : (byte)1;
                    var reloadFn = ((delegate* unmanaged<AtkModule*, byte, byte, void>*)
                        raptureAtk->AtkModule.VirtualTable)[FONT_RELOAD_VTABLE_INDEX];
                    reloadFn(&raptureAtk->AtkModule, lobbyFlag, 1);
                }
                finally
                {
                    if (isChineseArch)
                    {
                        raptureAtk->AtkModule.AtkTextureResourceManager.DefaultTextureScale =
                            keepDefaultScale2x ? TEXTURE_SCALE_2X : prevScale;
                    }
                }

                onFontReloadDispatched();
                return true;
            }
            catch (Exception ex)
            {
                onFontReloadFailed();
                DalamudServices.PluginLog.Warning(ex, "[HighResolutionUI] Failed to reload native fonts.");
                return false;
            }
            finally
            {
                Volatile.Write(ref reloadingFlag, 0);
            }
        }

        private bool EnsureHooksInstalled(out string errorMessage)
        {
            errorMessage = string.Empty;
            if (DoFileJobHook is not null)
            {
                return true;
            }

            try
            {
                using var process = Process.GetCurrentProcess();
                var mainModule = process.MainModule;
                var modBase = mainModule?.BaseAddress ?? 0;
                var modEnd = modBase + (mainModule?.ModuleMemorySize ?? 0);

                var getSyncAddr = (nint)ResourceManager.MemberFunctionPointers.GetResourceSync;
                var getAsyncAddr = (nint)ResourceManager.MemberFunctionPointers.GetResourceAsync;
                var textureOnLoadAddr = TryResolveTextureOnLoadFromVTable(modBase, modEnd);
                if (textureOnLoadAddr == 0)
                {
                    textureOnLoadAddr = TextureOnLoadSignature.ScanText();
                }

                nint lodConfigAddr = 0;
                nint checkFileStateAddr = 0;
                if (textureOnLoadAddr != 0 && modBase != 0)
                {
                    TryExtractLodConfigFromTextureOnLoad((byte*)textureOnLoadAddr, 0x90, modBase, modEnd, out lodConfigAddr);
                    TryExtractCheckFileStateFromTextureOnLoad((byte*)textureOnLoadAddr, 0x200, modBase, modEnd, out checkFileStateAddr);
                }

                if (lodConfigAddr == 0)
                {
                    lodConfigAddr = LodConfigSignature.GetStatic();
                }

                if (checkFileStateAddr == 0)
                {
                    checkFileStateAddr = CheckFileStateSignature.ScanText();
                }

                var doFileJobAddr = (nint)FileThread.MemberFunctionPointers.DoFileJob;
                var readFileAddr = ReadFileSignature.ScanText();
                var loadTexLocalAddr = LoadTexFileLocalSignature.ScanText();
                var updateTexCatAddr = UpdateTexCategorySignature.ScanText();

                if (getSyncAddr == 0 ||
                    getAsyncAddr == 0 ||
                    doFileJobAddr == 0 ||
                    readFileAddr == 0 ||
                    checkFileStateAddr == 0 ||
                    textureOnLoadAddr == 0 ||
                    loadTexLocalAddr == 0 ||
                    updateTexCatAddr == 0 ||
                    lodConfigAddr == 0)
                {
                    errorMessage = "Signature unresolved";
                    return false;
                }

                var interop = DService.Instance().Hook;
                ReadFileFunction          = Marshal.GetDelegateForFunctionPointer<ReadFileDelegate>(readFileAddr);
                LoadTexFileLocalFunction  = Marshal.GetDelegateForFunctionPointer<LoadTexFileLocalDelegate>(loadTexLocalAddr);
                UpdateTexCategoryFunction = Marshal.GetDelegateForFunctionPointer<UpdateTexCategoryDelegate>(updateTexCatAddr);
                LodConfigAddress          = lodConfigAddr;

                GetResourceSyncHook  = interop.HookFromAddress<GetResourceSyncDelegate>(getSyncAddr, GetResourceSyncDetour);
                GetResourceAsyncHook = interop.HookFromAddress<GetResourceAsyncDelegate>(getAsyncAddr, GetResourceAsyncDetour);
                DoFileJobHook        = interop.HookFromAddress<FileThread.Delegates.DoFileJob>(doFileJobAddr, DoFileJobDetour);
                CheckFileStateHook   = interop.HookFromAddress<CheckFileStateDelegate>(checkFileStateAddr, CheckFileStateDetour);
                TextureOnLoadHook    = interop.HookFromAddress<TextureOnLoadDelegate>(textureOnLoadAddr, TextureOnLoadDetour);

                GetResourceSyncHook.Enable();
                GetResourceAsyncHook.Enable();
                DoFileJobHook.Enable();
                CheckFileStateHook.Enable();
                TextureOnLoadHook.Enable();
                return true;
            }
            catch (Exception ex)
            {
                DisposeHooks();
                errorMessage = ex.Message;
                return false;
            }
        }

        private static nint TryResolveTextureOnLoadFromVTable(nint moduleBase, nint moduleEnd)
        {
            var textureMgr = GetTextureResourceManager();
            if (textureMgr == null || moduleBase == 0)
            {
                return 0;
            }

            var scanned = 0;
            for (var node = *(TextureResourceLinkNode**)textureMgr;
                 node != null && scanned < 256;
                 node = node->Next, scanned++)
            {
                var res = node->Resource;
                var handle = res != null ? res->TexFileResourceHandle : null;
                if (handle == null || handle->ResourceHandle.VirtualTable == null)
                {
                    continue;
                }

                // TextureResourceHandle::VirtualTable->Read (+0x100) 即原生纹理 OnLoad 入口，由 FFXIVClientStructs 自动维护槽位。
                var readFn = (nint)handle->ResourceHandle.VirtualTable->Read;
                if (readFn >= moduleBase && readFn < moduleEnd)
                {
                    return readFn;
                }
            }

            return 0;
        }

        internal static bool TryExtractLodConfigFromTextureOnLoad
        (
            byte*    fnCode,
            int      maxBytes,
            nint     moduleBase,
            nint     moduleEnd,
            out nint lodConfigAddress
        )
        {
            lodConfigAddress = 0;
            if (fnCode == null || maxBytes < 0x60 || moduleBase == 0)
            {
                return false;
            }

            // TextureOnLoad 头部：`48 8B 05 <rel32>` 加载 LodConfig 全局指针，随后 16 字节内读 `+0x0E` 并比较 `0xFF`。
            for (var i = 0x20; i <= maxBytes - 0x16; i++)
            {
                if (fnCode[i] != 0x48 || fnCode[i + 1] != 0x8B || fnCode[i + 2] != 0x05)
                {
                    continue;
                }

                var hasLodFieldCheck = false;
                for (var j = i + 7; j <= i + 0x14 && j <= maxBytes - 4; j++)
                {
                    if (fnCode[j] == 0x0F && fnCode[j + 1] == 0xB6 && fnCode[j + 2] == 0x50 && fnCode[j + 3] == 0x0E)
                    {
                        hasLodFieldCheck = true;
                        break;
                    }
                }

                if (!hasLodFieldCheck)
                {
                    continue;
                }

                var rel = *(int*)(fnCode + i + 3);
                var target = (nint)(fnCode + i + 7) + rel;
                if (target >= moduleBase && target < moduleEnd)
                {
                    lodConfigAddress = target;
                    return true;
                }
            }

            return false;
        }

        internal static bool TryExtractCheckFileStateFromTextureOnLoad
        (
            byte*    fnCode,
            int      maxBytes,
            nint     moduleBase,
            nint     moduleEnd,
            out nint checkFileStateAddress
        )
        {
            checkFileStateAddress = 0;
            if (fnCode == null || maxBytes < 0x160 || moduleBase == 0)
            {
                return false;
            }

            // 锚定 `cmp dword ptr [rbx+60h], 10h`（Utf8String 容量判定），其后依次调用字符串辅助函数与 CheckFileState。
            for (var i = 0x80; i <= maxBytes - 0x25; i++)
            {
                if (fnCode[i] != 0x83 || fnCode[i + 1] != 0x7B || fnCode[i + 2] != 0x60 || fnCode[i + 3] != 0x10)
                {
                    continue;
                }

                for (var j = i + 0x0C; j <= i + 0x24 && j <= maxBytes - 11; j++)
                {
                    if (fnCode[j] == 0x48 && fnCode[j + 1] == 0x8B && fnCode[j + 2] == 0xD0 &&
                        fnCode[j + 3] == 0x48 && fnCode[j + 4] == 0x8B && fnCode[j + 5] == 0xCF &&
                        fnCode[j + 6] == 0xE8)
                    {
                        var rel = *(int*)(fnCode + j + 7);
                        var target = (nint)(fnCode + j + 11) + rel;
                        if (target >= moduleBase && target < moduleEnd)
                        {
                            checkFileStateAddress = target;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private void DisposeHooks()
        {
            GetResourceSyncHook?.Dispose();
            GetResourceSyncHook = null;

            GetResourceAsyncHook?.Dispose();
            GetResourceAsyncHook = null;

            DoFileJobHook?.Dispose();
            DoFileJobHook = null;

            CheckFileStateHook?.Dispose();
            CheckFileStateHook = null;

            TextureOnLoadHook?.Dispose();
            TextureOnLoadHook = null;

            ReadFileFunction          = null;
            LoadTexFileLocalFunction  = null;
            UpdateTexCategoryFunction = null;
            LodConfigAddress          = 0;
        }

        private ResourceHandle* GetResourceSyncDetour
        (
            ResourceManager*       resourceManager,
            ResourceCategory*      category,
            uint*                  type,
            uint*                  hash,
            byte*                  path,
            GetResourceParameters* parameters,
            void*                  unkDebugPtr,
            uint                   unkDebugInt
        )
        {
            var isPartial = parameters != null && parameters->SegmentLength != 0U;
            if (registry.TryRedirect(ref path, isPartial, out var redirectedHash))
            {
                return GetResourceSyncHook!.Original(
                    resourceManager, category, type, &redirectedHash, path, parameters, unkDebugPtr, unkDebugInt);
            }

            return GetResourceSyncHook!.Original(
                resourceManager, category, type, hash, path, parameters, unkDebugPtr, unkDebugInt);
        }

        private ResourceHandle* GetResourceAsyncDetour
        (
            ResourceManager*                   resourceManager,
            ResourceCategory*                  category,
            uint*                              type,
            uint*                              hash,
            byte*                              path,
            GetResourceParameters*             parameters,
            [MarshalAs(UnmanagedType.U1)] bool hasHandleLock,
            void*                              unkDebugPtr,
            uint                               unkDebugInt
        )
        {
            var isPartial = parameters != null && parameters->SegmentLength != 0U;
            if (registry.TryRedirect(ref path, isPartial, out var redirectedHash))
            {
                return GetResourceAsyncHook!.Original(
                    resourceManager, category, type, &redirectedHash, path, parameters, hasHandleLock, unkDebugPtr, unkDebugInt);
            }

            return GetResourceAsyncHook!.Original(
                resourceManager, category, type, hash, path, parameters, hasHandleLock, unkDebugPtr, unkDebugInt);
        }

        private byte DoFileJobDetour
        (
            FileThread*     fileThread,
            FileDescriptor* descriptor,
            int             priority,
            bool            isSync
        )
        {
            var readFile = ReadFileFunction;
            if (descriptor == null ||
                descriptor->ResourceHandle == null ||
                readFile is null ||
                !registry.TryResolveLocalPath(descriptor->ResourceHandle, out var entry) ||
                !FontPackFiles.FitsDescriptor(entry.RootedPath) ||
                !File.Exists(entry.WindowsPath))
            {
                return DoFileJobHook!.Original(fileThread, descriptor, priority, isSync);
            }

            // 原生解包读取分支（FileMode.LoadUnpackedResource = 0）从 descriptor->FilePath (+0x70) 读取宽字符路径，
            // 并使用 8 字节对齐的 LocalFileInterface (+0x08 文件大小、+0x10 文件句柄、+0x20 打开标志)；返回前完整恢复原描述符字段。
            var localInterface = stackalloc ulong[LOCAL_FILE_INTERFACE_QWORDS];
            new Span<ulong>(localInterface, LOCAL_FILE_INTERFACE_QWORDS).Clear();
            var descriptorPath = descriptor->FilePath;
            Span<char> savedPath = stackalloc char[descriptorPath.Length];
            var savedMode = descriptor->FileMode;
            var savedInterface = descriptor->FileInterface;
            descriptorPath.CopyTo(savedPath);

            try
            {
                descriptor->FileMode = FileMode.LoadUnpackedResource;
                var srcSpan = entry.WindowsPath.AsSpan();

                descriptorPath.Clear();
                srcSpan[..Math.Min(srcSpan.Length, descriptorPath.Length - 1)].CopyTo(descriptorPath);
                descriptor->FileInterface = (FileInterface*)localInterface;

                return readFile(fileThread, descriptor, priority, isSync);
            }
            catch
            {
                return DoFileJobHook!.Original(fileThread, descriptor, priority, isSync);
            }
            finally
            {
                descriptor->FileMode      = savedMode;
                descriptor->FileInterface = savedInterface;
                savedPath.CopyTo(descriptorPath);
            }
        }

        private nint CheckFileStateDetour(nint service, ulong crc64)
        {
            if (registry.ContainsTexture(crc64))
            {
                textureFailedOnPurpose.Value = true;
                return 0;
            }

            return CheckFileStateHook!.Original(service, crc64);
        }

        private byte TextureOnLoadDetour
        (
            TextureResourceHandle* handle,
            FileDescriptor*        descriptor,
            byte                   unknown
        )
        {
            var result = TextureOnLoadHook!.Original(handle, descriptor, unknown);
            var forcedFallback = textureFailedOnPurpose.Value;
            textureFailedOnPurpose.Value = false;

            // 正式服未初始化全局 FileStateService 时，TextureOnLoad 在调用 CheckFileState 前即返回 0xF1；
            // 对已重定向的解包纹理同时依据描述符模式与返回码接管本地纹理解码。
            var isRedirectedUnpacked = descriptor != null &&
                                       descriptor->FileMode == FileMode.LoadUnpackedResource &&
                                       result != TEXTURE_LOAD_SUCCESS;
            if (!forcedFallback && !isRedirectedUnpacked)
            {
                return result;
            }

            var loadLocal = LoadTexFileLocalFunction;
            var updateCategory = UpdateTexCategoryFunction;
            if (loadLocal is null ||
                updateCategory is null ||
                handle == null ||
                !registry.TryResolveLocalPath((ResourceHandle*)handle, out _))
            {
                return result;
            }

            try
            {
                var lod = ResolveTextureLevelOfDetail(handle);
                result = loadLocal(handle, lod, descriptor, unknown);
                if (result == TEXTURE_LOAD_SUCCESS)
                {
                    updateCategory(handle);
                }
            }
            catch (Exception catchEx)
            {
                DalamudServices.PluginLog.Debug(catchEx, "Ignored exception.");
            }

            return result;
        }

        private int ResolveTextureLevelOfDetail(TextureResourceHandle* handle)
        {
            if (!handle->ChangeLod || LodConfigAddress == 0)
            {
                return 0;
            }

            var configPtr = *(nint*)LodConfigAddress;
            if (configPtr == 0)
            {
                return 0;
            }

            var rawLod = *(byte*)(configPtr + LOD_CONFIG_VALUE_OFFSET);
            return rawLod == byte.MaxValue ? 2 : rawLod;
        }

        private static bool IsPenumbraIPCReady()
        {
            try
            {
                return DalamudServices.PluginInterface
                    .GetIpcSubscriber<string, string>(PenumbraIPCNames[0])
                    .HasFunction;
            }
            catch
            {
                return false;
            }
        }

        private static bool DoesPenumbraSupplyFonts()
        {
            foreach (var ipcName in PenumbraIPCNames)
            {
                try
                {
                    var sub = DalamudServices.PluginInterface.GetIpcSubscriber<string, string>(ipcName);
                    if (!sub.HasFunction)
                    {
                        continue;
                    }

                    foreach (var probe in PenumbraProbePaths)
                    {
                        var resolved = sub.InvokeFunc(probe);
                        if (!string.IsNullOrWhiteSpace(resolved) &&
                            !string.Equals(resolved, probe, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
                catch (Exception catchEx)
                {
                    DalamudServices.PluginLog.Debug(catchEx, "Ignored exception.");
                }
            }

            return false;
        }
    }
}
