using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using OmenTools.Dalamud;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Common.Fishing;
using OmniToolbox.Items;
using OmniToolbox.NativeUI;
using TreeTools.Interop;

namespace OmniToolbox.TreePublic;

public readonly record struct FishDiscardPolicyInput
(
    uint ItemID,
    uint ItemUICategoryID,
    byte ItemRarity,
    bool IsSlotCollectable,
    bool IsItemAlwaysCollectable,
    bool IsItemUnlockable,
    bool IsProtectedExclusion,
    bool IsCatalogBigFish,
    bool CaughtInCurrentGuideSession,
    bool PreSessionOwned,
    bool DiscardNormalFish,
    bool DiscardBigFish,
    bool IsActiveTargetItem
);

/// <summary>
///     笔记补全自动丢弃纯策略：严格仅允许丢弃本次笔记补全期间新钓获的普通水产（或显式勾选的鱼王），
///     永远保留收藏品、可收录物品、非水产物资与开钓前背包已有堆叠。
/// </summary>
public static class AutoFishDiscardPolicy
{
    public const uint SEAFOOD_UI_CATEGORY_ID = 47;

    public static bool ShouldDiscard(in FishDiscardPolicyInput input)
    {
        if (!input.DiscardNormalFish && !input.DiscardBigFish)
            return false;

        if (input.ItemID == 0 || input.ItemUICategoryID != SEAFOOD_UI_CATEGORY_ID)
            return false;

        if (input.IsSlotCollectable || input.IsItemAlwaysCollectable)
            return false;

        if (input.IsItemUnlockable || input.IsProtectedExclusion)
            return false;

        if (input.IsActiveTargetItem || input.PreSessionOwned || !input.CaughtInCurrentGuideSession)
            return false;

        var isBigFish = input.IsCatalogBigFish || input.ItemRarity > 1;
        return isBigFish ? input.DiscardBigFish : input.DiscardNormalFish;
    }
}

public sealed unsafe partial class AutoFish
{
    private const int  GUIDE_MID_SESSION_DISCARD_SLOTS = 6;
    private const long DISCARD_SLOT_TIMEOUT_MS         = 3_000;
    private const long DISCARD_STEP_DELAY_MS           = 160;
    private const int  DISCARD_MAX_ATTEMPTS_PER_SLOT   = 2;

    private static readonly InventoryType[] PlayerBagContainers =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4
    ];

    private readonly record struct PendingDiscardSlot
    (
        InventoryType Container,
        int           Slot,
        uint          BaseItemID,
        int           InitialQuantity,
        long          RequestedAtMs,
        nint          ConfirmAddonPtr,
        ushort        ConfirmAddonID
    );

    private bool                                  guideMode;
    private HashSet<(uint BaseItemID, bool IsHQ)>? guidePreSessionOwned;
    private HashSet<uint>?                         guideCaughtFishIDs;

    private bool                 guideDiscardActive;
    private bool                 guideDiscardMidSession;
    private uint                 guideDiscardProtectedItemID;
    private PendingDiscardSlot?  pendingDiscardSlot;
    private bool                 discardCheckboxSent;
    private bool                 discardConfirmSent;
    private long                 nextDiscardActionAt;
    private int                  discardedStacksInPass;
    private readonly Dictionary<(InventoryType Container, int Slot), int>         discardSlotAttempts          = [];
    private readonly HashSet<(InventoryType Container, int Slot, uint BaseItemID)> failedDiscardSlotsInSession = [];

    public bool GuideAutoDiscardNormalFish
    {
        get => config.GuideAutoDiscardNormalFish;
        set
        {
            if (config.GuideAutoDiscardNormalFish == value)
                return;
            config.GuideAutoDiscardNormalFish = value;
            saveConfig();
        }
    }

    public bool GuideAutoDiscardBigFish
    {
        get => config.GuideAutoDiscardBigFish;
        set
        {
            if (config.GuideAutoDiscardBigFish == value)
                return;
            config.GuideAutoDiscardBigFish = value;
            saveConfig();
        }
    }

    public bool IsDiscardingGuideFish => guideDiscardActive;

    /// <summary>
    ///     在笔记补全启动时快照当前背包已有水产（按物品 ID 与品质分桶），后续自动丢弃绝不触碰原有堆叠。
    /// </summary>
    public static void CapturePreSessionFishInventory(HashSet<(uint BaseItemID, bool IsHQ)> snapshot)
    {
        snapshot.Clear();
        var inv = InventoryManager.Instance();
        if (inv == null)
            return;

        for (var c = 0; c < PlayerBagContainers.Length; c++)
        {
            var container = inv->GetInventoryContainer(PlayerBagContainers[c]);
            if (container == null || !container->IsLoaded)
                continue;

            for (var s = 0; s < container->Size; s++)
            {
                var slot = container->GetInventorySlot(s);
                if (slot == null || slot->ItemId == 0 || slot->Quantity == 0)
                    continue;

                var baseID = slot->GetBaseItemId();
                if (baseID == 0)
                    continue;

                if (LuminaGetter.TryGetRow<Item>(baseID, out var item) &&
                    item.ItemUICategory.RowId == AutoFishDiscardPolicy.SEAFOOD_UI_CATEGORY_ID)
                {
                    snapshot.Add((baseID, slot->IsHighQuality()));
                }
            }
        }
    }

    public void AttachGuideSession
    (
        HashSet<(uint BaseItemID, bool IsHQ)> preSessionOwned,
        HashSet<uint>                         caughtFishIDs
    )
    {
        guidePreSessionOwned = preSessionOwned;
        guideCaughtFishIDs   = caughtFishIDs;
        failedDiscardSlotsInSession.Clear();
    }

    public bool BeginGuideDiscardPass(uint protectedItemID = 0, bool midSession = false)
    {
        if (!config.GuideAutoDiscardNormalFish && !config.GuideAutoDiscardBigFish)
            return false;

        if (guidePreSessionOwned is null)
            return false;

        if (DalamudServices.Condition[ConditionFlag.InFlight])
            return false;

        guideCaughtFishIDs ??= [];
        RecordNewlyAppearedSessionFish();

        guideDiscardProtectedItemID = protectedItemID;
        discardSlotAttempts.Clear();
        if (!HasAnyDiscardableGuideSlot())
            return false;

        guideDiscardActive     = true;
        guideDiscardMidSession = midSession;
        pendingDiscardSlot     = null;
        discardCheckboxSent    = false;
        discardConfirmSent     = false;
        discardedStacksInPass  = 0;
        nextDiscardActionAt    = Environment.TickCount64;
        return true;
    }

    public void CancelGuideDiscardPass()
    {
        guideDiscardActive          = false;
        guideDiscardMidSession      = false;
        guideDiscardProtectedItemID = 0;
        pendingDiscardSlot          = null;
        discardCheckboxSent         = false;
        discardConfirmSent          = false;
        discardSlotAttempts.Clear();
    }

    public void TickGuideDiscardExternal()
    {
        if (guideDiscardActive && !IsEnabled)
            TickGuideDiscardPass(Environment.TickCount64);
    }

    private void RecordNewlyAppearedSessionFish()
    {
        if (guidePreSessionOwned is null || guideCaughtFishIDs is null)
            return;

        var inv = InventoryManager.Instance();
        if (inv == null)
            return;

        for (var c = 0; c < PlayerBagContainers.Length; c++)
        {
            var container = inv->GetInventoryContainer(PlayerBagContainers[c]);
            if (container == null || !container->IsLoaded)
                continue;

            for (var s = 0; s < container->Size; s++)
            {
                var slot = container->GetInventorySlot(s);
                if (slot == null || slot->ItemId == 0 || slot->Quantity == 0)
                    continue;

                var baseID = slot->GetBaseItemId();
                if (baseID == 0 || guidePreSessionOwned.Contains((baseID, slot->IsHighQuality())))
                    continue;

                if (LuminaGetter.TryGetRow<Item>(baseID, out var item) &&
                    item.ItemUICategory.RowId == AutoFishDiscardPolicy.SEAFOOD_UI_CATEGORY_ID)
                {
                    guideCaughtFishIDs.Add(baseID);
                }
            }
        }
    }

    private bool TickGuideDiscardPass(long now)
    {
        if (!guideDiscardActive)
            return false;

        if (!DalamudServices.ClientState.IsLoggedIn ||
            DalamudServices.Condition.IsBetweenAreas ||
            !UIModule.IsScreenReady())
            return true;

        if (DalamudServices.Condition[ConditionFlag.InFlight])
        {
            FinishGuideDiscardPass();
            return false;
        }

        // 钓鱼持竿态（含 PoleReady）服务器禁止丢弃背包物品：先退出钓鱼态并等待 Gathering 与动作硬直完全释放后再清理背包。
        if (IsInFishingStance(GetFishingHandler()))
        {
            if (now >= nextDiscardActionAt)
            {
                TryQuitFishing();
                nextDiscardActionAt = now + 500;
            }
            return true;
        }

        var actionMgr = ActionManager.Instance();
        if (DalamudServices.Condition[ConditionFlag.Gathering] ||
            DalamudServices.Condition[ConditionFlag.Jumping] ||
            DalamudServices.Condition.IsOccupiedInEvent ||
            (actionMgr != null && actionMgr->AnimationLock > 0.05f))
            return true;

        var inv = InventoryManager.Instance();
        var ctx = AgentInventoryContext.Instance();
        var agentInv = AgentInventory.Instance();
        if (inv == null || ctx == null || agentInv == null)
        {
            FinishGuideDiscardPass();
            return false;
        }

        if (pendingDiscardSlot is { } pending)
        {
            var curSlot = inv->GetInventorySlot(pending.Container, pending.Slot);
            var cleared = curSlot == null ||
                          curSlot->ItemId == 0 ||
                          curSlot->GetBaseItemId() != pending.BaseItemID ||
                          curSlot->Quantity < pending.InitialQuantity;
            if (cleared)
            {
                discardedStacksInPass++;
                pendingDiscardSlot  = null;
                discardCheckboxSent = false;
                discardConfirmSent  = false;
                nextDiscardActionAt = now + DISCARD_STEP_DELAY_MS;
                return true;
            }

            var yesnoPtr = DalamudServices.GameGUI.GetAddonByName(SELECT_YESNO_ADDON_NAME);
            if (yesnoPtr != nint.Zero)
            {
                var yesno = (AddonSelectYesno*)yesnoPtr.Address;
                if (yesno != null && yesno->AtkUnitBase.IsVisible)
                {
                    var matchesSpawned = pending.ConfirmAddonPtr != 0 &&
                                         (nint)yesno == pending.ConfirmAddonPtr &&
                                         yesno->Id == pending.ConfirmAddonID;
                    var dummyItemID = ctx->DiscardDummyItem.ItemId;
                    var dummyMatches = dummyItemID == 0 || (dummyItemID % 1_000_000u) == pending.BaseItemID;
                    var matchesContext = ctx->BlockingAddonId == yesno->Id &&
                                         ctx->BlockedInventoryId == pending.Container &&
                                         ctx->BlockedInventorySlotId == pending.Slot &&
                                         dummyMatches;
                    var matchesDialog = ctx->DialogType == 1 && dummyMatches;
                    var matchesPrompt = dummyMatches && IsDiscardPromptForItem(yesno, pending.BaseItemID);

                    if (!discardConfirmSent &&
                        (matchesSpawned || matchesContext || matchesDialog || matchesPrompt) &&
                        SelectYesnoConfirmation.TryConfirmWithCheckbox(yesno, ref discardCheckboxSent))
                    {
                        discardConfirmSent = true;
                    }
                }
            }

            if (now - pending.RequestedAtMs >= DISCARD_SLOT_TIMEOUT_MS)
            {
                var attempts = discardSlotAttempts.GetValueOrDefault((pending.Container, pending.Slot));
                if (attempts >= DISCARD_MAX_ATTEMPTS_PER_SLOT)
                    failedDiscardSlotsInSession.Add((pending.Container, pending.Slot, pending.BaseItemID));
                pendingDiscardSlot  = null;
                discardCheckboxSent = false;
                discardConfirmSent  = false;
                nextDiscardActionAt = now + DISCARD_STEP_DELAY_MS;
            }
            return true;
        }

        if (now < nextDiscardActionAt)
            return true;

        if (!TryFindNextDiscardableGuideSlot(inv, out var targetContainer, out var targetSlotIndex, out var targetSlotPtr, out var baseID))
        {
            FinishGuideDiscardPass();
            return false;
        }

        // 若已有不相关确认弹窗打开，等待其关闭，避免误操作。
        var existingYesno = DalamudServices.GameGUI.GetAddonByName(SELECT_YESNO_ADDON_NAME);
        if (existingYesno != nint.Zero && ((AddonSelectYesno*)existingYesno.Address)->AtkUnitBase.IsVisible)
        {
            nextDiscardActionAt = now + 250;
            return true;
        }

        var slotKey = (targetContainer, targetSlotIndex);
        discardSlotAttempts[slotKey] = discardSlotAttempts.GetValueOrDefault(slotKey) + 1;

        var initialQty = targetSlotPtr->Quantity;
        discardCheckboxSent = false;
        discardConfirmSent  = false;
        ctx->DiscardItem(targetSlotPtr, targetContainer, targetSlotIndex, agentInv->GetActiveAddonID(), -1);

        nint confirmAddonPtr = 0;
        ushort confirmAddonID = 0;
        var spawnedYesnoPtr = DalamudServices.GameGUI.GetAddonByName(SELECT_YESNO_ADDON_NAME);
        if (spawnedYesnoPtr != nint.Zero)
        {
            var spawnedYesno = (AddonSelectYesno*)spawnedYesnoPtr.Address;
            if (spawnedYesno != null && spawnedYesno->AtkUnitBase.IsVisible)
            {
                confirmAddonPtr = (nint)spawnedYesno;
                confirmAddonID  = spawnedYesno->Id;
            }
        }

        pendingDiscardSlot = new PendingDiscardSlot(
            targetContainer,
            targetSlotIndex,
            baseID,
            initialQty,
            now,
            confirmAddonPtr,
            confirmAddonID);
        return true;
    }

    private void FinishGuideDiscardPass()
    {
        var discarded = discardedStacksInPass;
        var wasMidSession = guideDiscardMidSession;
        CancelGuideDiscardPass();

        if (discarded > 0)
            DebugLog($"笔记补全已自动丢弃 {discarded} 组渔获（剩余空位 {GetEmptyBagSlots()}）");

        if (wasMidSession && isRunning)
        {
            arrivedAtCandidate = true;
            castAngleAttempts  = 0;
            castFacingApplied  = false;
            nextActionAt       = Environment.TickCount64 + 450;
        }
    }

    private bool HasAnyDiscardableGuideSlot()
    {
        var inv = InventoryManager.Instance();
        return inv != null && TryFindNextDiscardableGuideSlot(inv, out _, out _, out _, out _);
    }

    private static bool IsDiscardPromptForItem(AddonSelectYesno* yesno, uint baseItemID)
    {
        if (yesno == null || yesno->AtkValuesCount == 0 || baseItemID == 0 ||
            !LuminaGetter.TryGetRow<Item>(baseItemID, out var itemRow) || itemRow.Name.IsEmpty)
            return false;

        var val = yesno->AtkValues[0];
        if (val.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) ||
            !val.String.HasValue)
            return false;

        var prompt = GameUIHelper.NormalizePromptLine(new ReadOnlySeStringSpan(val.String.AsSpan()).ToString());
        return !string.IsNullOrEmpty(prompt) &&
               prompt.Contains(itemRow.Name.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private bool TryFindNextDiscardableGuideSlot
    (
        InventoryManager*  inv,
        out InventoryType  foundContainer,
        out int            foundSlotIndex,
        out InventoryItem* foundSlotPtr,
        out uint           foundBaseItemID
    )
    {
        foundContainer  = default;
        foundSlotIndex  = -1;
        foundSlotPtr    = null;
        foundBaseItemID = 0;

        if (guidePreSessionOwned is null || guideCaughtFishIDs is null)
            return false;

        for (var c = 0; c < PlayerBagContainers.Length; c++)
        {
            var containerType = PlayerBagContainers[c];
            var container = inv->GetInventoryContainer(containerType);
            if (container == null || !container->IsLoaded)
                continue;

            for (var s = 0; s < container->Size; s++)
            {
                if (discardSlotAttempts.GetValueOrDefault((containerType, s)) >= DISCARD_MAX_ATTEMPTS_PER_SLOT)
                    continue;

                var slot = container->GetInventorySlot(s);
                if (slot == null || slot->ItemId == 0 || slot->Quantity == 0)
                    continue;

                var baseID = slot->GetBaseItemId();
                if (baseID == 0 ||
                    failedDiscardSlotsInSession.Contains((containerType, s, baseID)) ||
                    !LuminaGetter.TryGetRow<Item>(baseID, out var item))
                    continue;

                var isSlotCollectable = slot->IsCollectable();
                var isUnlockable = DalamudServices.UnlockState.IsItemUnlockable(item);
                var isProtected = ProtectedItemExclusions.IsDefaultItem(baseID);
                var isCatalogBigFish = OmniFishCatalog.TryGet(baseID, out var catalogEntry) && catalogEntry.IsBigFish;

                var policyInput = new FishDiscardPolicyInput(
                    ItemID: baseID,
                    ItemUICategoryID: item.ItemUICategory.RowId,
                    ItemRarity: item.Rarity,
                    IsSlotCollectable: isSlotCollectable,
                    IsItemAlwaysCollectable: item.AlwaysCollectable,
                    IsItemUnlockable: isUnlockable,
                    IsProtectedExclusion: isProtected,
                    IsCatalogBigFish: isCatalogBigFish,
                    CaughtInCurrentGuideSession: guideCaughtFishIDs.Contains(baseID),
                    PreSessionOwned: guidePreSessionOwned.Contains((baseID, slot->IsHighQuality())),
                    DiscardNormalFish: config.GuideAutoDiscardNormalFish,
                    DiscardBigFish: config.GuideAutoDiscardBigFish,
                    IsActiveTargetItem: guideDiscardProtectedItemID != 0 && baseID == guideDiscardProtectedItemID);

                if (AutoFishDiscardPolicy.ShouldDiscard(in policyInput))
                {
                    foundContainer  = containerType;
                    foundSlotIndex  = s;
                    foundSlotPtr    = slot;
                    foundBaseItemID = baseID;
                    return true;
                }
            }
        }

        return false;
    }
}
