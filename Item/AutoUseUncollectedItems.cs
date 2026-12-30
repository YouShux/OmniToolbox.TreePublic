using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.Exd;
using Lumina.Excel.Sheets;
using Newtonsoft.Json;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmenTools.Threading;
using OmniToolbox.Collections;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Config;
using OmniToolbox.Items;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoUseUncollectedItems : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoUseUncollectedItemsTitle",
            ["Description"] = "AutoUseUncollectedItemsDescription",
            ["Collection.Category.FieldNote"] = "Collection.Category.FieldNote",
            ["Collection.Category.SoulShard"] = "Collection.Category.SoulShard",
            ["Feature.AutoUseUncollectedItems.BlindBoxHint"] = "Feature.AutoUseUncollectedItems.BlindBoxHint",
            ["Feature.AutoUseUncollectedItems.FolkloreTomes"] = "Feature.AutoUseUncollectedItems.FolkloreTomes",
            ["Feature.AutoUseUncollectedItems.SecretRecipeBooks"] = "Feature.AutoUseUncollectedItems.SecretRecipeBooks"
        });

    private readonly Config                                               config;
    private readonly Func<CollectionType, IReadOnlyList<CollectionEntry>> getCollections;
    private readonly CollectionSourceService                              sourceService;
    private readonly Dictionary<uint, CollectionType>                     itemTypes         = [];
    private readonly Dictionary<uint, long>           blindBoxRetryAt   = [];
    private readonly Throttler<ulong>                 fieldNoteRequests = new();
    private readonly Dictionary<uint, (Item Row, ItemActionKind Action, int JobID)?> collectibleMetadata = [];
    private readonly Dictionary<uint, bool> collectibleChecks = [];
    private readonly Dictionary<uint, bool> blindBoxChecks = [];
    private readonly List<(InventoryType Container, int Slot, uint ItemID, uint BaseItemID)> blindBoxCandidates = [];
    private TaskHelper?                               taskHelper;

    public AutoUseUncollectedItems
    (
        TreeHouseConfig                                      configStore,
        Func<CollectionType, IReadOnlyList<CollectionEntry>> getCollections,
        CollectionSourceService                              sourceService
    )
    {
        config              = configStore.GetOrCreate<Config>(ModuleName);
        this.getCollections = getCollections;
        this.sourceService  = sourceService;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        if (itemTypes.Count == 0)
        {
            foreach (var type in SupportedTypes)
            {
                if (type == CollectionType.BlindBox)
                    continue;

                foreach (var entry in getCollections(type))
                {
                    if (entry.ItemID is { } itemID)
                        itemTypes.TryAdd(itemID, type);
                }
            }
        }
        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));

        taskHelper = new()
        {
            RetryIntervalMS = 100,
            TimeoutMS = 10_000
        };
        activation.Add(taskHelper);
        activation.OnStopping(taskHelper.Abort);
        if (!FrameworkManager.Instance().Reg(OnUpdate, 500))
            throw new InvalidOperationException("Uncollected item use update registration failed.");
    }

    protected override void OnStop()
    {
        taskHelper = null;
        collectibleMetadata.Clear();
        collectibleChecks.Clear();
        blindBoxChecks.Clear();
        blindBoxCandidates.Clear();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        DrawCharacters();

        using var table = ImRaii.Table("AutoUseUncollectedItemsCategories", 4, ImGuiTableFlags.SizingStretchSame);
        if (!table)
            return false;

        foreach (var type in SupportedTypes)
        {
            ImGui.TableNextColumn();
            var enabled = config.EnabledTypes.Contains(type);
            var typeLabel = OmniLoc.Get($"Collection.Category.{type}");
            if (OmniControls.Checkbox(typeLabel, ref enabled))
            {
                if (enabled)
                    config.EnabledTypes.Add(type);
                else
                    config.EnabledTypes.Remove(type);

                SaveHostConfig?.Invoke();
            }

            if (type == CollectionType.BlindBox)
            {
                ImGui.SameLine();
                OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.AutoUseUncollectedItems.BlindBoxHint"), referenceText: typeLabel);
            }
        }

        ImGui.TableNextColumn();
        if (OmniControls.Checkbox(
                OmniLoc.Get(this, "Feature.AutoUseUncollectedItems.SecretRecipeBooks"),
                ref config.UseSecretRecipeBooks))
            SaveHostConfig?.Invoke();

        ImGui.TableNextColumn();
        if (OmniControls.Checkbox(
                OmniLoc.Get(this, "Feature.AutoUseUncollectedItems.FolkloreTomes"),
                ref config.UseFolkloreTomes))
            SaveHostConfig?.Invoke();

        ImGui.TableNextColumn();
        if (OmniControls.Checkbox(
                OmniLoc.Get("Collection.Category.FieldNote"),
                ref config.UseFieldNotes))
            SaveHostConfig?.Invoke();

        ImGui.TableNextColumn();
        if (OmniControls.Checkbox(
                OmniLoc.Get("Collection.Category.SoulShard"),
                ref config.UseSoulShards))
            SaveHostConfig?.Invoke();

        return false;
    }

    private void DrawCharacters()
    {
        using var cellPadding = ImRaii.PushStyle(
            ImGuiStyleVar.CellPadding,
            new Vector2(ImGui.GetStyle().CellPadding.X, OmniTheme.Scale(2f)));
        var rowHeight = MathF.Max(OmniTheme.CheckboxSize(),
            MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight()));
        var nameLabel = OmniLoc.Get("Feature.AutoLogin.Column.CharacterName");
        var worldLabel = OmniLoc.Get("Feature.AutoLogin.Column.World");
        var actionLabel = OmniLoc.Get("Common.Actions");
        var addLabel = OmniLoc.Get("Common.Add");
        var deleteLabel = OmniLoc.Get("Common.Delete");
        var addSize = OmniControls.CompactButtonSize(addLabel);
        var deleteSize = OmniControls.CompactButtonSize(deleteLabel);
        var actionWidth = MathF.Max(OmniTextMeasurements.Measure(actionLabel).X, MathF.Max(addSize.X, deleteSize.X));
        var nameWidth = ImGui.GetFontSize() * 6f;
        var worldWidth = ImGui.GetFontSize() * 6f;
        foreach (var character in config.Characters)
        {
            nameWidth = MathF.Max(nameWidth, OmniTextMeasurements.Measure(character.CharacterName).X);
            worldWidth = MathF.Max(worldWidth,
                OmniTextMeasurements.Measure(LuminaWrapper.GetWorldName(character.WorldID)).X + ImGui.GetTextLineHeight());
        }

        var rowStride = rowHeight + ImGui.GetStyle().CellPadding.Y * 2f;
        var border = ImGui.GetStyle().ChildBorderSize * 2f;
        var inlineHeight = OmniControls.AdaptiveInlineTableHeight(
            rowStride * (config.Characters.Count + 1) + border,
            rowStride * 5f + border,
            out var scroll);
        var tableHeight = scroll ? inlineHeight : 0f;
        using var table = OmniControls.DataTable(
            "##AutoUseUncollectedItemsCharacters",
            ["##enabled", nameLabel, worldLabel, actionLabel],
            [OmniControls.MeasureCheckbox(string.Empty).X, nameWidth, worldWidth, actionWidth],
            [OmniControls.MeasureCheckbox(string.Empty).X, nameWidth, worldWidth, actionWidth], out var detailLayout,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.NoSavedSettings |
            ImGuiTableFlags.SizingStretchProp | (scroll ? ImGuiTableFlags.ScrollY : ImGuiTableFlags.None),
            2, new Vector2(ImGui.GetContentRegionAvail().X, tableHeight), stretchColumn: 1);
        if (!table)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        OmniControls.BeginTableHeaderRow(rowHeight);
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
        var allEnabled = config.Characters.Count > 0 && config.Characters.All(static character => character.Enabled);
        using (ImRaii.Disabled(config.Characters.Count == 0))
        {
            OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowHeight);
            if (OmniControls.Checkbox("##allCharactersEnabled", ref allEnabled))
            {
                foreach (var character in config.Characters)
                    character.Enabled = allEnabled;
                SaveHostConfig?.Invoke();
            }
        }

        if (!detailLayout)
        {
            OmniControls.TableHeader(nameLabel, rowHeight);
            OmniControls.TableHeader(worldLabel, rowHeight);
            OmniControls.TableHeader(actionLabel, rowHeight);
        }

        var removeIndex = -1;
        for (var index = 0; index < config.Characters.Count; index++)
        {
            var character = config.Characters[index];
            using var characterID = ImRaii.PushId(index);
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
            ImGui.TableNextColumn();
            OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowHeight);
            if (OmniControls.Checkbox("##enabled", ref character.Enabled))
                SaveHostConfig?.Invoke();

            OmniControls.NextTableField(nameLabel, detailLayout);
            if (detailLayout)
                OmniControls.TableTextWrappedCentered(character.CharacterName);
            else
                OmniControls.TableTextCentered(character.CharacterName, rowHeight);

            OmniControls.NextTableField(worldLabel, detailLayout);
            OmniControls.TableWorldNameCentered(LuminaWrapper.GetWorldName(character.WorldID), rowHeight);

            OmniControls.NextTableField(actionLabel, detailLayout);
            OmniControls.CenterTableItem(deleteSize, rowHeight);
            if (OmniControls.SmallButton($"{deleteLabel}##delete", false, deleteSize))
                removeIndex = index;
        }

        if (removeIndex >= 0)
        {
            config.Characters.RemoveAt(removeIndex);
            SaveHostConfig?.Invoke();
        }

        var player = DalamudServices.ObjectTable.LocalPlayer;
        var contentID = DalamudServices.PlayerState.ContentId;
        ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
        ImGui.TableSetColumnIndex(detailLayout ? 0 : 3);
        using (ImRaii.Disabled(!DalamudServices.ClientState.IsLoggedIn || !DalamudServices.PlayerState.IsLoaded ||
                             player is null || contentID == 0 ||
                             config.Characters.Any(character => character.ContentID == contentID)))
        {
            OmniControls.CenterTableItem(addSize, rowHeight);
            if (OmniControls.SmallButton($"{addLabel}##add", false, addSize) && player is not null)
            {
                config.Characters.Add(new()
                {
                    ContentID = contentID,
                    CharacterName = player.Name,
                    WorldID = DalamudServices.PlayerState.HomeWorld.RowId
                });
                SaveHostConfig?.Invoke();
            }
        }
    }

    private void OnUpdate(IFramework framework)
    {
        if (Activation.IsStopping || DalamudServices.IsUnloading || taskHelper is not { IsBusy: false } helper)
            return;

        var condition = DalamudServices.Condition;
        if (!DalamudServices.ClientState.IsLoggedIn || !DalamudServices.PlayerState.IsLoaded ||
            DalamudServices.PlayerState.ContentId == 0 ||
            !config.Characters.Any(character => character.Enabled && character.ContentID == DalamudServices.PlayerState.ContentId) ||
            DalamudServices.ObjectTable.LocalPlayer is null ||
            !condition.IsIdle || condition.IsOnMount ||
            condition[ConditionFlag.Jumping] || condition[ConditionFlag.UsingFashionAccessory] ||
            LocalPlayerState.Instance().IsMoving)
            return;

        var actionManager = ActionManager.Instance();
        var inventoryContext = AgentInventoryContext.Instance();
        var inventoryManager = InventoryManager.Instance();
        if (actionManager == null || inventoryContext == null || inventoryManager == null ||
            actionManager->AnimationLock > 0)
            return;

        if (!TryFindUsableItem(inventoryManager, out var slot, out var isBlindBox))
            return;

        var baseItemID = slot->GetBaseItemId();
        var itemID = slot->GetItemId();
        if (Activation.IsStopping || DalamudServices.IsUnloading || helper.IsBusy ||
            (isBlindBox ? !IsBlindBoxAvailable(baseItemID, itemID) : !IsCollectibleAvailable(*slot)) ||
            actionManager->GetActionStatus(ActionType.Item, itemID) != 0)
            return;
        var quantity = inventoryManager->GetInventoryItemCount(baseItemID, false, false, false);
        if (inventoryContext->UseItem(itemID) != 0)
        {
            DelayBlindBox(baseItemID);
            return;
        }

        helper.Enqueue(() =>
            {
                if (DalamudServices.IsUnloading || !DalamudServices.ClientState.IsLoggedIn)
                    return true;

                var currentManager = InventoryManager.Instance();
                return currentManager != null &&
                       currentManager->GetInventoryItemCount(baseItemID, false, false, false) < quantity;
            },
            "AutoUseUncollectedItems.WaitUse",
            timeoutMS: 5_000,
            timeoutAction: () => DelayBlindBox(baseItemID));
    }

    private bool TryFindUsableItem(InventoryManager* manager, out InventoryItem* result, out bool isBlindBox)
    {
        collectibleChecks.Clear();
        blindBoxChecks.Clear();
        blindBoxCandidates.Clear();
        result = null;
        isBlindBox = false;
        var searchBlindBoxes = config.EnabledTypes.Contains(CollectionType.BlindBox);
        var searchItems = true;
        var hasEmptySlot = false;
        foreach (var type in Inventories.Player)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded)
            {
                if (!searchBlindBoxes || hasEmptySlot)
                    break;
                searchItems = false;
                continue;
            }

            for (var index = 0; index < container->Size; index++)
            {
                var slot = container->GetInventorySlot(index);
                if (slot == null)
                    continue;
                if (slot->ItemId == 0)
                {
                    hasEmptySlot = true;
                    continue;
                }
                if (!searchItems)
                    continue;
                if (CanUseCollectible(*slot))
                {
                    result = slot;
                    return true;
                }
                if (searchBlindBoxes)
                    blindBoxCandidates.Add((type, index, slot->GetItemId(), slot->GetBaseItemId()));
            }
            if (!searchItems && hasEmptySlot)
                break;
        }

        if (!searchBlindBoxes || !hasEmptySlot)
            return false;

        foreach (var candidate in blindBoxCandidates)
        {
            if (!CanOpenBlindBox(candidate.BaseItemID, candidate.ItemID))
                continue;

            var container = manager->GetInventoryContainer(candidate.Container);
            if (container == null || !container->IsLoaded || candidate.Slot >= container->Size)
                continue;
            var slot = container->GetInventorySlot(candidate.Slot);
            if (slot == null || slot->GetItemId() != candidate.ItemID || slot->GetBaseItemId() != candidate.BaseItemID)
                continue;

            result = slot;
            isBlindBox = true;
            return true;
        }

        return false;
    }

    private bool CanUseCollectible(InventoryItem slot)
    {
        var itemID = slot.GetItemId();
        if (collectibleChecks.TryGetValue(itemID, out var result))
            return result;

        result = IsCollectibleAvailable(slot);
        collectibleChecks.Add(itemID, result);
        return result;
    }

    private bool IsCollectibleAvailable(InventoryItem slot)
    {
        var itemID = slot.GetBaseItemId();
        if (!collectibleMetadata.TryGetValue(itemID, out var metadata) &&
            LuminaGetter.TryGetRow<Item>(itemID, out var row))
        {
            if (row.ItemAction.IsValid)
            {
                var action = row.ItemAction.Value;
                metadata = (row, (ItemActionKind)action.Action.RowId, action.Data[0]);
            }
            collectibleMetadata.Add(itemID, metadata);
        }
        if (metadata is not { } info)
            return false;

        var actionKind = info.Action;
        var enabled = actionKind switch
        {
            ItemActionKind.BuddyEquip => config.EnabledTypes.Contains(CollectionType.Barding),
            ItemActionKind.SecretRecipeBook => config.UseSecretRecipeBooks,
            ItemActionKind.FolkloreTome => config.UseFolkloreTomes,
            ItemActionKind.FieldNote => config.UseFieldNotes,
            ItemActionKind.SoulShard => config.UseSoulShards,
            _ => itemTypes.TryGetValue(itemID, out var type) && config.EnabledTypes.Contains(type)
        };
        if (!enabled)
            return false;

        if (actionKind == ItemActionKind.FieldNote)
        {
            if (!IsFieldNoteUncollected(itemID))
                return false;
        }
        else if (actionKind == ItemActionKind.SoulShard)
        {
            var crescent = PublicContentOccultCrescent.GetInstance();
            if (crescent == null || !crescent->StateLoaded)
                return false;

            var state = PublicContentOccultCrescent.GetState();
            var jobID = info.JobID;
            if (state == null || jobID >= state->SupportJobLevels.Length || state->SupportJobLevels[jobID] != 0)
                return false;
        }
        else if (!DalamudServices.UnlockState.IsItemUnlockable(info.Row) ||
                 DalamudServices.UnlockState.IsItemUnlocked(info.Row))
        {
            return false;
        }

        return ActionManager.Instance()->GetActionStatus(ActionType.Item, slot.GetItemId()) == 0;
    }

    private bool IsFieldNoteUncollected(uint itemID)
    {
        var uiState = UIState.Instance();
        var row = ExdModule.GetItemRowById(itemID);
        if (uiState == null || row == null)
            return false;

        long unlockState;
        using (CollectibleUnlockHookScope.EnterNativeOnly())
        {
            unlockState = uiState->IsItemActionUnlocked(row);
        }

        if (unlockState is not (1 or 2) && fieldNoteRequests.Throttle(DalamudServices.PlayerState.ContentId, 30_000))
            BozjaRequestCommand.RequestWarResultNotebook();

        return unlockState == 2;
    }

    private bool CanOpenBlindBox(uint baseItemID, uint itemID)
    {
        if (blindBoxChecks.TryGetValue(itemID, out var result))
            return result;

        result = IsBlindBoxAvailable(baseItemID, itemID);
        blindBoxChecks.Add(itemID, result);
        return result;
    }

    private bool IsBlindBoxAvailable(uint blindBoxItemID, uint itemID)
    {
        if (blindBoxRetryAt.TryGetValue(blindBoxItemID, out var retryAt) &&
            Environment.TickCount64 < retryAt)
            return false;
        blindBoxRetryAt.Remove(blindBoxItemID);

        var pool = sourceService.GetBlindBoxDropPool(blindBoxItemID);
        if (pool.Count == 0 ||
            ActionManager.Instance()->GetActionStatus(ActionType.Item, itemID) != 0)
            return false;

        // 收录页的盲盒池包含无法由 UnlockState 标记的普通奖励，按奖励池实际的解锁状态判断。
        foreach (var rewardItemID in pool)
        {
            if (LuminaGetter.TryGetRow<Item>(rewardItemID, out var item) &&
                !DalamudServices.UnlockState.IsItemUnlocked(item))
                return true;
        }

        return false;
    }

    private void DelayBlindBox(uint itemID)
    {
        if (sourceService.GetBlindBoxDropPool(itemID).Count != 0)
            blindBoxRetryAt[itemID] = Environment.TickCount64 + 60_000;
    }

    private sealed class Config
    {
        public List<CharacterSettings> Characters = [];

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public HashSet<CollectionType> EnabledTypes = [.. SupportedTypes];

        public bool UseSecretRecipeBooks = true;
        public bool UseFolkloreTomes     = true;
        public bool UseFieldNotes        = true;
        public bool UseSoulShards        = true;
    }

    private sealed class CharacterSettings
    {
        public ulong ContentID;
        public string CharacterName = string.Empty;
        public uint WorldID;
        public bool Enabled = true;
    }

    private enum ItemActionKind : uint
    {
        BuddyEquip = 1013,
        SecretRecipeBook = 2136,
        FolkloreTome = 4107,
        FieldNote = 19743,
        SoulShard = 43142
    }

    private static readonly CollectionType[] SupportedTypes =
    [
        CollectionType.Mount,
        CollectionType.Minion,
        CollectionType.Emote,
        CollectionType.Hairstyle,
        CollectionType.TripleTriadCard,
        CollectionType.Barding,
        CollectionType.Orchestrion,
        CollectionType.Portrait,
        CollectionType.FashionAccessory,
        CollectionType.Glasses,
        CollectionType.RidingMap,
        CollectionType.BlindBox
    ];
}
