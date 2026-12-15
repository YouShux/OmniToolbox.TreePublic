using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.NativeUI;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class LeveCompletionMark : OmniModuleBase
{
    // 对应 JournalDetail.uld PartList 6 Part 21（详情横幅右上角绿色完成勾），与 24px 行高及 14px 文本匹配。
    private static readonly Vector2 CheckTextureCoordinates = new(472f, 48f);
    private static readonly Vector2 CheckTextureSize        = new(48f, 48f);
    private static readonly AddonEvent[] ObservedEvents =
    [
        AddonEvent.PostSetup,
        AddonEvent.PostRequestedUpdate,
        AddonEvent.PostRefresh,
        AddonEvent.PostDraw,
        AddonEvent.PreFinalize
    ];

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface,
        PreviewImageURL =
            "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Interface/LeveCompletionMark-1.png"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "LeveCompletionMarkTitle",
            ["Description"] = "LeveCompletionMarkDescription"
        });

    private readonly AddonImageOverlayHost                       overlayHost          = new(detachOnAddonMismatch: false);
    private readonly HashSet<nint>                               activeNodesForAddon  = [];
    private readonly HashSet<nint>                               visitedNodesForAddon = [];
    private readonly Dictionary<(string Name, ushort Level), ushort> handlerByNameLevel = [];
    private readonly Dictionary<string, ushort>                  handlerByName        = new(StringComparer.Ordinal);
    private Dictionary<(string Name, ushort Level), ushort>?     exdByNameLevel;
    private Dictionary<string, ushort>?                          exdByName;
    private AddonEventRegistry?                                  addonEvents;
    private nint                                                 cachedHandlerAddress;
    private int                                                  cachedHandlerSignature = -1;

    protected override void OnStart(FeatureLifetime activation)
    {
        addonEvents = new(DalamudServices.AddonLifecycle);
        activation.OnStopping(addonEvents.Dispose);

        for (var index = 0; index < ObservedEvents.Length; index++)
        {
            addonEvents.Register(ObservedEvents[index], GUILD_LEVE_ADDON_NAME, OnAddon);
        }

        var addon = GetGuildLeveAddon();
        if (addon != null)
        {
            ApplyToGuildLeveAddon(addon);
        }
    }

    protected override void OnStop()
    {
        addonEvents = null;
        ClearAllOverlays();
        overlayHost.Dispose();
        InvalidateHandlerCache();
        activeNodesForAddon.Clear();
        visitedNodesForAddon.Clear();
    }

    protected override void OnDestroy()
    {
        ClearAllOverlays();
        overlayHost.Dispose();
    }

    private void OnAddon
    (
        AddonEvent eventType,
        AddonArgs  args
    )
    {
        var addonAddress = args.Addon.Address;
        if (addonAddress == nint.Zero)
        {
            return;
        }

        if (eventType == AddonEvent.PreFinalize)
        {
            overlayHost.ClearOverlaysForAddon(addonAddress);
            InvalidateHandlerCache();
            return;
        }

        if (eventType != AddonEvent.PostDraw)
        {
            InvalidateHandlerCache();
        }

        ApplyToGuildLeveAddon((AtkUnitBase*)addonAddress);
    }

    private void ApplyToGuildLeveAddon(AtkUnitBase* addon)
    {
        var addonAddress = (nint)addon;
        if (addon == null ||
            !addon->IsFullyLoaded() ||
            !DalamudServices.ClientState.IsLoggedIn)
        {
            overlayHost.HideAllOverlaysForAddon(addonAddress);
            return;
        }

        var questManager = QuestManager.Instance();
        if (questManager == null)
        {
            overlayHost.HideAllOverlaysForAddon(addonAddress);
            return;
        }

        RefreshHandlerCache();
        activeNodesForAddon.Clear();
        visitedNodesForAddon.Clear();

        // GuildLeve.uld 含两个 TreeList：Node 7 为佣兵/大国防联军理符，Node 23 为采集/制作理符（下方避让职业按钮栏）。
        ApplyToTreeList(addon, BATTLE_TREE_LIST_NODE_ID, questManager);
        ApplyToTreeList(addon, CRAFT_TREE_LIST_NODE_ID, questManager);
        overlayHost.HideInactiveOverlaysForAddon(addonAddress, activeNodesForAddon);
    }

    private void ApplyToTreeList
    (
        AtkUnitBase*  addon,
        uint          treeListNodeID,
        QuestManager* questManager
    )
    {
        var treeListNode = addon->GetNodeById(treeListNodeID);
        if (treeListNode == null || !treeListNode->IsVisible())
        {
            return;
        }

        var treeList = treeListNode->GetAsAtkComponentTreeList();
        if (treeList == null)
        {
            return;
        }

        var addonAddress = (nint)addon;
        var listHeight = treeList->OwnerNode != null
            ? (int)treeList->OwnerNode->AtkResNode.Height
            : int.MaxValue;
        var y = -treeList->ScrollOffset;
        var collapsed = false;
        var itemCount = (int)Math.Min(treeList->Items.LongCount, MAX_LEVE_ROWS);

        for (var index = 0; index < itemCount; index++)
        {
            var entry = treeList->Items[index].Value;
            if (entry == null)
            {
                continue;
            }

            var itemType = entry->Type;
            var itemHeight = entry->Height;
            if (collapsed)
            {
                if (itemType.HasFlag(TreeListItemType.LastItemInGroup))
                {
                    collapsed = false;
                }

                continue;
            }

            if (y + itemHeight < 0)
            {
                y += itemHeight;
                if (itemType.HasFlag(TreeListItemType.Group) &&
                    !entry->State.HasFlag(TreeListItemState.Expanded))
                {
                    collapsed = true;
                }

                continue;
            }

            if (y > listHeight)
            {
                break;
            }

            y += itemHeight;
            if (itemType.HasFlag(TreeListItemType.Group) &&
                !entry->State.HasFlag(TreeListItemState.Expanded))
            {
                collapsed = true;
            }

            if (entry->IsHidden ||
                entry->Renderer == null ||
                itemType.HasFlag(TreeListItemType.SectionHeader) ||
                itemType.HasFlag(TreeListItemType.Group))
            {
                continue;
            }

            var renderer = entry->Renderer;
            if (renderer->ListItemIndex != index)
            {
                continue;
            }

            var ownerNode = renderer->AtkComponentButton.AtkComponentBase.OwnerNode;
            if (ownerNode == null || !ownerNode->AtkResNode.IsVisible())
            {
                continue;
            }

            var levelNode = renderer->UldManager.SearchNodeById(LEVEL_TEXT_NODE_ID);
            if (levelNode == null)
            {
                continue;
            }

            var targetKey = (nint)levelNode;
            if (!visitedNodesForAddon.Add(targetKey))
            {
                continue;
            }

            if (TryResolveLeveID(entry, out var leveID) && questManager->IsLevequestComplete(leveID))
            {
                if (ApplyOverlay(levelNode, addonAddress))
                {
                    activeNodesForAddon.Add(targetKey);
                }
            }
            else
            {
                overlayHost.HideOverlay(levelNode);
            }
        }
    }

    private bool TryResolveLeveID
    (
        AtkComponentTreeListItem* entry,
        out ushort                leveID
    )
    {
        leveID = 0;
        if (entry == null || entry->StringValues.LongCount < 1)
        {
            return false;
        }

        var rawName = ReadCStringText(entry->StringValues[0].Value);
        if (rawName.Length == 0)
        {
            return false;
        }

        ushort level = 0;
        var hasLevel = entry->StringValues.LongCount >= 2 &&
                       TryParseLevel(ReadCStringText(entry->StringValues[1].Value), out level);

        if (TryLookupLeveID(rawName, hasLevel, level, out leveID))
        {
            return true;
        }

        var strippedName = StripLeadingPrivateUseChars(rawName);
        return strippedName.Length != rawName.Length &&
               strippedName.Length > 0 &&
               TryLookupLeveID(strippedName, hasLevel, level, out leveID);
    }

    private bool TryLookupLeveID
    (
        string     name,
        bool       hasLevel,
        ushort     level,
        out ushort leveID
    )
    {
        if (hasLevel &&
            handlerByNameLevel.TryGetValue((name, level), out leveID) &&
            leveID != 0)
        {
            return true;
        }

        EnsureExdCache();
        if (hasLevel &&
            exdByNameLevel!.TryGetValue((name, level), out leveID) &&
            leveID != 0)
        {
            return true;
        }

        if (handlerByName.TryGetValue(name, out leveID) && leveID != 0)
        {
            return true;
        }

        if (exdByName!.TryGetValue(name, out leveID) && leveID != 0)
        {
            return true;
        }

        leveID = 0;
        return false;
    }

    private void RefreshHandlerCache()
    {
        var handler = FindActiveGuildleveHandler();
        var handlerAddress = (nint)handler;
        if (handler == null)
        {
            if (cachedHandlerAddress != nint.Zero)
            {
                InvalidateHandlerCache();
            }

            return;
        }

        var signature = ComputeHandlerSignature(handler);
        if (handlerAddress == cachedHandlerAddress && signature == cachedHandlerSignature)
        {
            return;
        }

        handlerByNameLevel.Clear();
        handlerByName.Clear();
        cachedHandlerAddress   = handlerAddress;
        cachedHandlerSignature = signature;

        for (var catIndex = 0; catIndex < handler->AssignmentLists.Count; catIndex++)
        {
            ref var categoryList = ref handler->AssignmentLists[catIndex];
            for (var groupIndex = 0; groupIndex < categoryList.Groups.Count; groupIndex++)
            {
                ref var group = ref categoryList.Groups[groupIndex];
                for (var subIndex = 0; subIndex < group.SubLists.Count; subIndex++)
                {
                    ref var subList = ref group.SubLists[subIndex];
                    for (var leveIndex = 0; leveIndex < subList.Leves.Count; leveIndex++)
                    {
                        ref var leve = ref subList.Leves[leveIndex];
                        if (leve.LeveId == 0)
                        {
                            continue;
                        }

                        var name = leve.Name.ToString().Trim();
                        if (name.Length == 0)
                        {
                            continue;
                        }

                        RegisterLookup(handlerByNameLevel, handlerByName, name, leve.ClassJobLevel, leve.LeveId);
                    }
                }
            }
        }
    }

    private void InvalidateHandlerCache()
    {
        cachedHandlerAddress   = nint.Zero;
        cachedHandlerSignature = -1;
        handlerByNameLevel.Clear();
        handlerByName.Clear();
    }

    private void EnsureExdCache()
    {
        if (exdByNameLevel is not null && exdByName is not null)
        {
            return;
        }

        var byNameLevel = new Dictionary<(string Name, ushort Level), ushort>(2048);
        var byName = new Dictionary<string, ushort>(2048, StringComparer.Ordinal);
        if (LuminaGetter.TryGet<Leve>(out var sheet))
        {
            foreach (var row in sheet)
            {
                if (row.RowId is 0 or > ushort.MaxValue)
                {
                    continue;
                }

                var name = row.Name.ExtractText().Trim();
                if (name.Length == 0)
                {
                    continue;
                }

                RegisterLookup(byNameLevel, byName, name, row.ClassJobLevel, (ushort)row.RowId);
            }
        }

        exdByNameLevel = byNameLevel;
        exdByName      = byName;
    }

    private static void RegisterLookup
    (
        Dictionary<(string Name, ushort Level), ushort> byNameLevel,
        Dictionary<string, ushort>                      byName,
        string                                          name,
        ushort                                          level,
        ushort                                          leveID
    )
    {
        var pairKey = (name, level);
        if (byNameLevel.TryGetValue(pairKey, out var existingPair))
        {
            if (existingPair != leveID)
            {
                byNameLevel[pairKey] = 0;
            }
        }
        else
        {
            byNameLevel[pairKey] = leveID;
        }

        if (byName.TryGetValue(name, out var existingName))
        {
            if (existingName != leveID)
            {
                byName[name] = 0;
            }
        }
        else
        {
            byName[name] = leveID;
        }
    }

    private static GuildleveAssignmentEventHandler* FindActiveGuildleveHandler()
    {
        var framework = EventFramework.Instance();
        if (framework == null)
        {
            return null;
        }

        foreach (var entry in framework->EventHandlerModule.EventHandlerMap)
        {
            var eventHandler = entry.Item2.Value;
            if (eventHandler != null &&
                eventHandler->Info.EventId.ContentId == EventHandlerContent.GuildLeveAssignment)
            {
                return (GuildleveAssignmentEventHandler*)eventHandler;
            }
        }

        return null;
    }

    private static int ComputeHandlerSignature(GuildleveAssignmentEventHandler* handler)
    {
        var hash = new HashCode();
        hash.Add(handler->CurrentLeveType);
        hash.Add(handler->AssignmentLists.Count);
        for (var catIndex = 0; catIndex < handler->AssignmentLists.Count; catIndex++)
        {
            ref var categoryList = ref handler->AssignmentLists[catIndex];
            hash.Add(categoryList.Groups.Count);
            for (var groupIndex = 0; groupIndex < categoryList.Groups.Count; groupIndex++)
            {
                ref var group = ref categoryList.Groups[groupIndex];
                for (var subIndex = 0; subIndex < group.SubLists.Count; subIndex++)
                {
                    ref var subList = ref group.SubLists[subIndex];
                    hash.Add(subList.Leves.Count);
                    if (subList.Leves.Count > 0)
                    {
                        hash.Add(subList.Leves[0].LeveId);
                    }
                }
            }
        }

        return hash.ToHashCode();
    }

    private static string ReadCStringText(byte* pointer) =>
        pointer == null
            ? string.Empty
            : MemoryHelper.ReadSeStringNullTerminated((nint)pointer).TextValue.Trim();

    private static string StripLeadingPrivateUseChars(string text)
    {
        var start = 0;
        while (start < text.Length && text[start] is >= '\uE000' and <= '\uF8FF')
        {
            start++;
        }

        return start == 0 ? text : text[start..].TrimStart();
    }

    private static bool TryParseLevel
    (
        string     text,
        out ushort level
    )
    {
        var value = 0;
        var hasDigits = false;
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (ch is >= '0' and <= '9')
            {
                hasDigits = true;
                value     = value * 10 + (ch - '0');
                if (value > ushort.MaxValue)
                {
                    level = 0;
                    return false;
                }
            }
            else if (hasDigits)
            {
                break;
            }
        }

        if (!hasDigits || value <= 0)
        {
            level = 0;
            return false;
        }

        level = (ushort)value;
        return true;
    }

    private bool ApplyOverlay
    (
        AtkResNode* levelNode,
        nint        addonAddress
    )
    {
        var checkHeight = CHECK_DISPLAY_WIDTH * CheckTextureSize.Y / CheckTextureSize.X;
        var targetSize = new Vector2(CHECK_DISPLAY_WIDTH, checkHeight);
        // Comp 1015 的等级文本（Node 4，x=352 w=62 右对齐）左侧留白宽裕，将绿勾对齐于其左缘构成整齐纵列。
        var targetPosition = new Vector2(
            levelNode->GetXFloat() - CHECK_DISPLAY_WIDTH + CHECK_HORIZONTAL_OFFSET,
            levelNode->GetYFloat() + (levelNode->GetHeight() - checkHeight) * 0.5f);
        return overlayHost.ApplyOverlay(
            levelNode,
            addonAddress,
            CHECK_TEXTURE_PATH,
            CheckTextureCoordinates,
            CheckTextureSize,
            targetPosition,
            targetSize);
    }

    private void ClearAllOverlays()
    {
        var liveAddon = (nint)GetGuildLeveAddon();
        overlayHost.ClearAllOverlays(addonAddress => liveAddon != nint.Zero && addonAddress == liveAddon);
    }

    private static AtkUnitBase* GetGuildLeveAddon()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        return unitManager == null ? null : unitManager->GetAddonByName(GUILD_LEVE_ADDON_NAME);
    }

    #region 常量

    private const string GUILD_LEVE_ADDON_NAME    = "GuildLeve";
    private const string CHECK_TEXTURE_PATH       = "ui/uld/Journal_Detail.tex";
    private const uint   BATTLE_TREE_LIST_NODE_ID = 7;
    private const uint   CRAFT_TREE_LIST_NODE_ID  = 23;
    private const uint   LEVEL_TEXT_NODE_ID       = 4;
    private const int    MAX_LEVE_ROWS            = 1_024;
    private const float  CHECK_DISPLAY_WIDTH      = 24f;
    private const float  CHECK_HORIZONTAL_OFFSET  = 8f;

    #endregion
}
