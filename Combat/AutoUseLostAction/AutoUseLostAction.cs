using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Combat;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Game;
using BattleNpcSubKind = FFXIVClientStructs.FFXIV.Client.Game.Object.BattleNpcSubKind;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaStatus = Lumina.Excel.Sheets.Status;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class AutoUseLostAction : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "Feature.AutoUseLostAction.Title",
            ["Description"] = "Feature.AutoUseLostAction.Description",
            ["AutoReplenish"] = "Feature.AutoUseLostAction.AutoReplenish",
            ["AutoReplenish.Help"] = "Feature.AutoUseLostAction.AutoReplenish.Help",
            ["Category.All"] = "Feature.AutoUseLostAction.Category.All",
            ["Help.SelfCombatBuff"] = "Feature.AutoUseLostAction.Help.SelfCombatBuff",
            ["Help.BannerBuff"] = "Feature.AutoUseLostAction.Help.BannerBuff",
            ["Help.BannerMeditation"] = "Feature.AutoUseLostAction.Help.BannerMeditation",
            ["Help.Focus"] = "Feature.AutoUseLostAction.Help.Focus",
            ["Help.HostileCooldown"] = "Feature.AutoUseLostAction.Help.HostileCooldown",
            ["Help.HostileDot"] = "Feature.AutoUseLostAction.Help.HostileDot",
            ["Help.HostileDebuff"] = "Feature.AutoUseLostAction.Help.HostileDebuff",
            ["Help.HostileLowHp"] = "Feature.AutoUseLostAction.Help.HostileLowHp",
            ["Help.AversionAoe"] = "Feature.AutoUseLostAction.Help.AversionAoe",
            ["Help.EmergencyDefense"] = "Feature.AutoUseLostAction.Help.EmergencyDefense",
            ["Help.ProvokeBuff"] = "Feature.AutoUseLostAction.Help.ProvokeBuff",
            ["Help.SingleHeal"] = "Feature.AutoUseLostAction.Help.SingleHeal",
            ["Help.AreaHeal"] = "Feature.AutoUseLostAction.Help.AreaHeal",
            ["Help.Raise"] = "Feature.AutoUseLostAction.Help.Raise",
            ["Help.Sacrifice"] = "Feature.AutoUseLostAction.Help.Sacrifice",
            ["Help.PartyBuff"] = "Feature.AutoUseLostAction.Help.PartyBuff",
            ["Help.SelfBuff"] = "Feature.AutoUseLostAction.Help.SelfBuff",
            ["Help.AversionBuff"] = "Feature.AutoUseLostAction.Help.AversionBuff",
            ["Help.Dispel"] = "Feature.AutoUseLostAction.Help.Dispel",
            ["Help.Swift"] = "Feature.AutoUseLostAction.Help.Swift",
            ["Help.Stealth"] = "Feature.AutoUseLostAction.Help.Stealth",
            ["Help.Impetus"] = "Feature.AutoUseLostAction.Help.Impetus",
            ["Help.Perception"] = "Feature.AutoUseLostAction.Help.Perception",
            ["Help.FairTrade"] = "Feature.AutoUseLostAction.Help.FairTrade",
            ["Help.FontOfSkill"] = "Feature.AutoUseLostAction.Help.FontOfSkill"
        });

    private readonly record struct EquippedSlot
    (
        int           SlotIndex,
        uint          ActionID,
        byte          CurCharges,
        byte          MaxCharges,
        LostActionDef? Definition
    )
    {
        public bool IsExhausted =>
            Definition is { HasLimitedUses: true } && MaxCharges > 0 && CurCharges == 0;
    }

    private readonly Settings config;
    private readonly byte[] rememberedSlotRowID = new byte[DUTY_SLOT_COUNT];
    private readonly long[] slotReplenishLockUntil = new long[DUTY_SLOT_COUNT];
    private readonly Dictionary<uint, long> recentSelfActionLocks = [];
    private readonly Dictionary<(uint ActionID, ulong TargetID), long> recentTargetLocks = [];
    private readonly Dictionary<ulong, long> deadPartySince = [];
    private readonly List<ulong> staleDeadKeys = [];
    private readonly List<uint> staleSelfLockKeys = [];
    private readonly List<(uint ActionID, ulong TargetID)> staleTargetLockKeys = [];
    private LostActionCategory selectedCategory = LostActionCategory.Offensive;
    private uint lastTerritoryID;
    private long nextGlobalActionAt;

    public AutoUseLostAction(Settings config)
    {
        this.config = config;
        NormalizeConfig(config);
    }

    public override bool HasSettings => true;

    public override bool DrawSettings() => Panel.Draw(this, config);

    protected override void OnStart(FeatureLifetime activation)
    {
        ClearRuntimeState();
        activation.Add(ClearRuntimeState);

        var framework = FrameworkManager.Instance();
        // 每帧检查以捕捉读条/动画锁末段的原生动作队列窗口，非博兹雅区域首步即返回。
        if (!framework.Reg(OnUpdate))
        {
            throw new InvalidOperationException("Auto use lost action update registration failed.");
        }

        activation.OnStopping(() => framework.Unreg(OnUpdate));
    }

    private void ClearRuntimeState()
    {
        Array.Clear(rememberedSlotRowID);
        Array.Clear(slotReplenishLockUntil);
        recentSelfActionLocks.Clear();
        recentTargetLocks.Clear();
        deadPartySince.Clear();
        staleDeadKeys.Clear();
        staleSelfLockKeys.Clear();
        staleTargetLockKeys.Clear();
        lastTerritoryID = 0;
        nextGlobalActionAt = 0;
    }

    private void OnUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        if (!DalamudServices.ClientState.IsLoggedIn)
        {
            if (lastTerritoryID != 0)
            {
                ClearRuntimeState();
            }

            return;
        }

        var territoryID = DalamudServices.ClientState.TerritoryType;
        var bozja = PublicContentBozja.GetInstance();
        if (!IsBozjaTerritory(territoryID) && bozja == null)
        {
            if (lastTerritoryID != 0)
            {
                ClearRuntimeState();
            }

            return;
        }

        if (lastTerritoryID != territoryID)
        {
            Array.Clear(rememberedSlotRowID);
            Array.Clear(slotReplenishLockUntil);
            deadPartySince.Clear();
            lastTerritoryID = territoryID;
        }

        if (DalamudServices.ObjectTable.LocalPlayer is not { IsDead: false } player ||
            IsBlockedByCondition())
        {
            return;
        }

        var actionManager = ActionManager.Instance();
        if (actionManager == null)
        {
            return;
        }

        var now = Environment.TickCount64;
        var slot0 = ReadDutySlot(bozja, actionManager, 0);
        var slot1 = ReadDutySlot(bozja, actionManager, 1);

        UpdateRememberedSlot(slot0);
        UpdateRememberedSlot(slot1);

        if (now < nextGlobalActionAt)
        {
            return;
        }

        if (config.AutoReplenishFromHolster &&
            TryReplenishExhaustedSlots(bozja, actionManager, player, slot0, slot1, now))
        {
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
            return;
        }

        var def0 = slot0 is { IsExhausted: false, Definition: { } d0 } ? d0 : null;
        var def1 = slot1 is { IsExhausted: false, Definition: { } d1 } ? d1 : null;
        if (def0 is null && def1 is null)
        {
            if (deadPartySince.Count > 0)
            {
                deadPartySince.Clear();
            }

            return;
        }

        var castRemaining = player.IsCasting ? MathF.Max(0f, player.TotalCastTime - player.CurrentCastTime) : 0f;
        if (castRemaining > QUEUE_WINDOW_SECONDS || actionManager->AnimationLock > QUEUE_WINDOW_SECONDS)
        {
            return;
        }

        var inQueueWindow = player.IsCasting || actionManager->AnimationLock > 0.01f;
        var inCombat = DalamudServices.Condition[ConditionFlag.InCombat];
        var isMoving = LocalPlayerState.Instance().IsMoving;
        var hasInstantCast = HasAnyStatus(player, STATUS_SWIFTCAST, STATUS_LOST_CHAINSPELL);

        CombatCharacterSnapshot.Refresh();
        PruneExpiredLocks(now);

        // 两个任务技能槽按业务优先级有序尝试，每次最多施放一个动作。
        if (def0 is not null && def1 is not null && def1.Priority < def0.Priority)
        {
            (def0, def1) = (def1, def0);
        }

        if (def0 is not null &&
            TryExecuteSkill(actionManager, player, def0, territoryID, now, inQueueWindow, inCombat, isMoving, hasInstantCast))
        {
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
            return;
        }

        if (def1 is not null &&
            TryExecuteSkill(actionManager, player, def1, territoryID, now, inQueueWindow, inCombat, isMoving, hasInstantCast))
        {
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
        }
    }

    private void UpdateRememberedSlot(EquippedSlot slot)
    {
        if (slot.ActionID == 0)
        {
            return;
        }

        if (slot.Definition is { HasLimitedUses: true } def)
        {
            rememberedSlotRowID[slot.SlotIndex] = def.MycRowID;
        }
        else
        {
            rememberedSlotRowID[slot.SlotIndex] = 0;
        }
    }

    private bool TryReplenishExhaustedSlots
    (
        PublicContentBozja* bozja,
        ActionManager*      actionManager,
        IPlayerCharacter    player,
        EquippedSlot        slot0,
        EquippedSlot        slot1,
        long                now
    )
    {
        if (bozja == null || player.IsCasting || actionManager->AnimationLock > REPLENISH_ANIMATION_LOCK_MAX)
        {
            return false;
        }

        var state = PublicContentBozja.GetState();
        if (state == null)
        {
            return false;
        }

        return TryReplenishSlot(bozja, state, slot0, now) ||
               TryReplenishSlot(bozja, state, slot1, now);
    }

    private bool TryReplenishSlot
    (
        PublicContentBozja* bozja,
        BozjaState*         state,
        EquippedSlot        slot,
        long                now
    )
    {
        if (now < slotReplenishLockUntil[slot.SlotIndex])
        {
            return false;
        }

        byte targetRowID = 0;
        if (slot.IsExhausted && slot.Definition is { } def)
        {
            targetRowID = def.MycRowID;
        }
        else if (slot.ActionID == 0)
        {
            targetRowID = rememberedSlotRowID[slot.SlotIndex];
        }

        if (targetRowID == 0)
        {
            return false;
        }

        var holsterIndex = state->HolsterActions.IndexOf(targetRowID);
        if (holsterIndex < 0)
        {
            return false;
        }

        slotReplenishLockUntil[slot.SlotIndex] = now + HOLSTER_REPLENISH_LOCK_MS;
        return bozja->UseFromHolster((uint)holsterIndex, (uint)slot.SlotIndex);
    }

    private bool TryExecuteSkill
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        uint             territoryID,
        long             now,
        bool             inQueueWindow,
        bool             inCombat,
        bool             isMoving,
        bool             hasInstantCast
    )
    {
        var setting = GetOrCreateSkillSetting(config, def);
        if (!setting.Enabled)
        {
            return false;
        }

        if (def.RequiresStationary && isMoving && !hasInstantCast)
        {
            return false;
        }

        if (IsSelfLocked(def.ActionID, now))
        {
            return false;
        }

        return def.Behavior switch
        {
            SkillBehavior.EmergencyDefense =>
                TryExecuteEmergencyDefense(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat),
            SkillBehavior.TargetHeal =>
                TryExecuteTargetHeal(actionManager, player, def, setting.Threshold, inQueueWindow),
            SkillBehavior.FullCure =>
                TryExecuteFullCure(actionManager, player, def, setting.Threshold, inQueueWindow),
            SkillBehavior.Raise =>
                TryExecuteRaise(actionManager, player, def, setting.Threshold, now, inQueueWindow, isSacrifice: false),
            SkillBehavior.SacrificeRaise =>
                TryExecuteRaise(actionManager, player, def, setting.Threshold, now, inQueueWindow, isSacrifice: true),
            SkillBehavior.SelfBuffAnytime =>
                TryExecuteSelfBuffAnytime(actionManager, player, def, setting.Threshold, now, inQueueWindow),
            SkillBehavior.PartyBuffAnytime =>
                TryExecutePartyBuffAnytime(actionManager, player, def, setting.Threshold, now, inQueueWindow),
            SkillBehavior.SelfCombatBuff =>
                TryExecuteSelfCombatBuff(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat),
            SkillBehavior.BannerBuff =>
                TryExecuteBannerBuff(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat, requireStationary: false, isMoving),
            SkillBehavior.BannerMeditation =>
                TryExecuteBannerBuff(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat, requireStationary: true, isMoving),
            SkillBehavior.FocusStack =>
                TryExecuteFocusStack(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat),
            SkillBehavior.ProvokeBuff =>
                TryExecuteProvokeBuff(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat),
            SkillBehavior.AversionBuff =>
                TryExecuteAversionBuff(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat),
            SkillBehavior.AversionAoe =>
                TryExecuteAversionAoe(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat),
            SkillBehavior.HostileDot =>
                TryExecuteHostileSelfAoeDot(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat),
            SkillBehavior.HostileDebuff =>
                TryExecuteHostileDebuff(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat),
            SkillBehavior.SeraphStrike =>
                TryExecuteSeraphStrike(actionManager, player, def, setting.Threshold, now, inQueueWindow, inCombat),
            SkillBehavior.HostileCooldown =>
                TryExecuteHostileCooldown(actionManager, player, def, setting.Threshold, inQueueWindow, inCombat),
            SkillBehavior.HostileLowHp =>
                TryExecuteHostileLowHp(actionManager, player, def, setting.Threshold, inQueueWindow, inCombat),
            SkillBehavior.Dispel =>
                TryExecuteDispel(actionManager, player, def, now, inQueueWindow, inCombat),
            SkillBehavior.MovementBuff =>
                TryExecuteMovementBuff(actionManager, player, def, now, inQueueWindow, isMoving),
            SkillBehavior.Stealth =>
                TryExecuteStealth(actionManager, player, def, now, inQueueWindow, inCombat),
            SkillBehavior.Perception =>
                TryExecutePerception(actionManager, def, territoryID, now, inQueueWindow),
            _ => false
        };
    }

    private bool TryExecuteEmergencyDefense
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              hpThresholdPercent,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat || HasStatus(player, def.PrimaryStatusID))
        {
            return false;
        }

        var hpRatio = player.MaxHp > 0 ? (float)player.CurrentHp / player.MaxHp : 1f;
        var emergency = hpRatio < hpThresholdPercent / 100f || HasIncomingTankBusterOrAoe(player);
        if (!emergency || !TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + BUFF_APPLY_LOCK_MS;
        return true;
    }

    private static bool TryExecuteTargetHeal
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              hpThresholdPercent,
        bool             inQueueWindow
    )
    {
        var lowestRatio = hpThresholdPercent / 100f;
        IBattleChara? best = null;

        ConsiderHealCandidate(actionManager, def.ActionID, player, player, inQueueWindow, ref lowestRatio, ref best);

        foreach (var member in DalamudServices.PartyList)
        {
            if (member.GameObject is not { } partyObject ||
                partyObject.GameObjectId == player.GameObjectID ||
                CombatCharacterSnapshot.Find(partyObject.GameObjectId, partyObject.EntityId) is not IBattleChara ally)
            {
                continue;
            }

            ConsiderHealCandidate(actionManager, def.ActionID, player, ally, inQueueWindow, ref lowestRatio, ref best);
        }

        return best is not null && TryUseActionOnTarget(actionManager, def.ActionID, player, best, inQueueWindow);
    }

    private static bool TryExecuteFullCure
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              hpThresholdPercent,
        bool             inQueueWindow
    )
    {
        var threshold = hpThresholdPercent / 100f;
        var needHeal = player.MaxHp > 0 && (float)player.CurrentHp / player.MaxHp < threshold;

        if (!needHeal)
        {
            var maxDistSq = FULL_CURE_RADIUS * FULL_CURE_RADIUS;
            foreach (var member in DalamudServices.PartyList)
            {
                if (member.GameObject is not { } partyObject ||
                    partyObject.GameObjectId == player.GameObjectID ||
                    CombatCharacterSnapshot.Find(partyObject.GameObjectId, partyObject.EntityId) is not IBattleChara ally ||
                    ally.IsDead || ally.CurrentHp == 0 || ally.MaxHp == 0)
                {
                    continue;
                }

                if (Vector3.DistanceSquared(player.Position, ally.Position) <= maxDistSq &&
                    (float)ally.CurrentHp / ally.MaxHp < threshold)
                {
                    needHeal = true;
                    break;
                }
            }
        }

        return needHeal && TryUseSelfAction(actionManager, def.ActionID, inQueueWindow);
    }

    private bool TryExecuteRaise
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              delaySeconds,
        long             now,
        bool             inQueueWindow,
        bool             isSacrifice
    )
    {
        if (isSacrifice && HasStatus(player, STATUS_SACRIFICE))
        {
            return false;
        }

        var delayMs = delaySeconds * 1000L;
        IBattleChara? best = null;
        var earliestDeadAt = long.MaxValue;

        foreach (var member in DalamudServices.PartyList)
        {
            if (member.GameObject is not { } partyObject ||
                partyObject.GameObjectId == player.GameObjectID ||
                CombatCharacterSnapshot.Find(partyObject.GameObjectId, partyObject.EntityId) is not IBattleChara ally)
            {
                continue;
            }

            if (!ally.IsDead)
            {
                deadPartySince.Remove(ally.GameObjectID);
                continue;
            }

            if (!deadPartySince.TryGetValue(ally.GameObjectID, out var deadSince))
            {
                deadSince = now;
                deadPartySince[ally.GameObjectID] = deadSince;
            }

            if (now - deadSince < delayMs ||
                IsTargetLocked(def.ActionID, ally.GameObjectID, now) ||
                !ally.IsTargetable ||
                HasStatus(ally, STATUS_RAISE) ||
                !CanCastOnTarget(actionManager, def.ActionID, player, ally, inQueueWindow))
            {
                continue;
            }

            if (deadSince < earliestDeadAt)
            {
                earliestDeadAt = deadSince;
                best = ally;
            }
        }

        PruneDeadPartyEntries();

        if (best is null || !TryUseActionOnTarget(actionManager, def.ActionID, player, best, inQueueWindow))
        {
            return false;
        }

        recentTargetLocks[(def.ActionID, best.GameObjectID)] = now + RAISE_TARGET_LOCK_MS;
        return true;
    }

    private bool TryExecuteSelfBuffAnytime
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              refreshSeconds,
        long             now,
        bool             inQueueWindow
    )
    {
        if (!NeedsStatusRefresh(player, def.PrimaryStatusID, def.SecondaryStatusID, refreshSeconds))
        {
            return false;
        }

        if (!TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + BUFF_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecutePartyBuffAnytime
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              refreshSeconds,
        long             now,
        bool             inQueueWindow
    )
    {
        if (!IsTargetLocked(def.ActionID, player.GameObjectID, now) &&
            NeedsStatusRefresh(player, def.PrimaryStatusID, def.SecondaryStatusID, refreshSeconds) &&
            TryUseActionOnTarget(actionManager, def.ActionID, player, player, inQueueWindow))
        {
            recentTargetLocks[(def.ActionID, player.GameObjectID)] = now + BUFF_APPLY_LOCK_MS;
            return true;
        }

        foreach (var member in DalamudServices.PartyList)
        {
            if (member.GameObject is not { } partyObject ||
                partyObject.GameObjectId == player.GameObjectID ||
                CombatCharacterSnapshot.Find(partyObject.GameObjectId, partyObject.EntityId) is not IBattleChara ally ||
                ally.IsDead || !ally.IsTargetable ||
                IsTargetLocked(def.ActionID, ally.GameObjectID, now) ||
                !NeedsStatusRefresh(ally, def.PrimaryStatusID, def.SecondaryStatusID, refreshSeconds))
            {
                continue;
            }

            if (TryUseActionOnTarget(actionManager, def.ActionID, player, ally, inQueueWindow))
            {
                recentTargetLocks[(def.ActionID, ally.GameObjectID)] = now + BUFF_APPLY_LOCK_MS;
                return true;
            }
        }

        return false;
    }

    private bool TryExecuteSelfCombatBuff
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              minTargetHpPercent,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat)
        {
            return false;
        }

        if (def.PrimaryStatusID != 0 &&
            HasAnyStatus(player, def.PrimaryStatusID, def.SecondaryStatusID))
        {
            return false;
        }

        if (def.ActionID == ACTION_LOST_FONT_OF_MAGIC &&
            player.MaxMp > 0 &&
            (float)player.CurrentMp / player.MaxMp < FONT_OF_MAGIC_MIN_MP_RATIO)
        {
            return false;
        }

        if (!HasQualifiedCombatEnemy(player, minTargetHpPercent))
        {
            return false;
        }

        if (!TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + BUFF_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecuteBannerBuff
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              minTargetHpPercent,
        long             now,
        bool             inQueueWindow,
        bool             inCombat,
        bool             requireStationary,
        bool             isMoving
    )
    {
        if (!inCombat || (requireStationary && isMoving) || HasAnyBannerStatus(player))
        {
            return false;
        }

        if (!HasQualifiedCombatEnemy(player, minTargetHpPercent))
        {
            return false;
        }

        if (!TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + BUFF_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecuteFocusStack
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              desiredStacks,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat || GetStatusStacks(player, STATUS_BOOST) >= desiredStacks)
        {
            return false;
        }

        if (!TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + FOCUS_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecuteProvokeBuff
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              refreshSeconds,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat || !NeedsStatusRefresh(player, def.PrimaryStatusID, 0, refreshSeconds))
        {
            return false;
        }

        if (!TryFindHostileTarget(actionManager, def.ActionID, player, 0, inQueueWindow, out var target))
        {
            return false;
        }

        if (!TryUseActionOnTarget(actionManager, def.ActionID, player, target, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + BUFF_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecuteAversionBuff
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              refreshSeconds,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat || !HasCombatEnemyWithStatus(player, def.EnemyRequiredStatusID, AVERSION_SCAN_RANGE))
        {
            return false;
        }

        return TryExecutePartyBuffAnytime(actionManager, player, def, refreshSeconds, now, inQueueWindow);
    }

    private bool TryExecuteAversionAoe
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              minEnemyCountForSpam,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat)
        {
            return false;
        }

        var maxDistSq = AVERSION_AOE_RANGE * AVERSION_AOE_RANGE;
        var enemyCount = 0;
        var shouldTrigger = false;

        foreach (var candidate in CombatCharacterSnapshot.BattleCharas)
        {
            if (candidate.IsDead ||
                !candidate.IsTargetable ||
                candidate.CurrentHp == 0 ||
                !IsEnemyBattleNPC(candidate) ||
                (candidate.StatusFlags & StatusFlags.InCombat) == 0 ||
                HasInvulnerableStatus(candidate))
            {
                continue;
            }

            if (Vector3.DistanceSquared(player.Position, candidate.Position) > maxDistSq)
            {
                continue;
            }

            enemyCount++;

            if (candidate.IsCasting && candidate.IsCastInterruptible)
            {
                shouldTrigger = true;
                break;
            }

            if (def.EnemyRequiredStatusID != 0 &&
                HasStatus(candidate, def.EnemyRequiredStatusID) &&
                NeedsStatusRefresh(candidate, def.PrimaryStatusID, 0, DOT_REFRESH_SECONDS))
            {
                shouldTrigger = true;
                break;
            }
        }

        if (!shouldTrigger && (minEnemyCountForSpam <= 0 || enemyCount < minEnemyCountForSpam))
        {
            return false;
        }

        if (!TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + AOE_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecuteHostileSelfAoeDot
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              minTargetHpPercent,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat)
        {
            return false;
        }

        var minRatio = minTargetHpPercent / 100f;
        var maxDistSq = FLARE_STAR_RANGE * FLARE_STAR_RANGE;
        var hasValidTarget = false;

        foreach (var candidate in CombatCharacterSnapshot.BattleCharas)
        {
            if (candidate.IsDead ||
                !candidate.IsTargetable ||
                candidate.CurrentHp == 0 ||
                candidate.MaxHp == 0 ||
                !IsEnemyBattleNPC(candidate) ||
                (candidate.StatusFlags & StatusFlags.InCombat) == 0 ||
                HasInvulnerableStatus(candidate) ||
                (float)candidate.CurrentHp / candidate.MaxHp < minRatio)
            {
                continue;
            }

            if (Vector3.DistanceSquared(player.Position, candidate.Position) > maxDistSq)
            {
                continue;
            }

            if (NeedsStatusRefresh(candidate, def.PrimaryStatusID, 0, DOT_REFRESH_SECONDS))
            {
                hasValidTarget = true;
                break;
            }
        }

        if (!hasValidTarget || !TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + TARGET_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecuteHostileDebuff
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              minTargetHpPercent,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat)
        {
            return false;
        }

        var minRatio = minTargetHpPercent / 100f;
        if (TargetManager.Target is IBattleChara selected &&
            IsValidHostileCandidate(actionManager, def.ActionID, player, selected, minRatio, requireInCombat: false, inQueueWindow) &&
            !IsTargetLocked(def.ActionID, selected.GameObjectID, now) &&
            NeedsStatusRefresh(selected, def.PrimaryStatusID, 0, DOT_REFRESH_SECONDS) &&
            TryUseActionOnTarget(actionManager, def.ActionID, player, selected, inQueueWindow))
        {
            recentTargetLocks[(def.ActionID, selected.GameObjectID)] = now + TARGET_APPLY_LOCK_MS;
            return true;
        }

        IBattleChara? best = null;
        uint bestHp = 0;
        foreach (var candidate in CombatCharacterSnapshot.BattleCharas)
        {
            if (!IsValidHostileCandidate(actionManager, def.ActionID, player, candidate, minRatio, requireInCombat: true, inQueueWindow) ||
                IsTargetLocked(def.ActionID, candidate.GameObjectID, now) ||
                !NeedsStatusRefresh(candidate, def.PrimaryStatusID, 0, DOT_REFRESH_SECONDS))
            {
                continue;
            }

            if (candidate.CurrentHp > bestHp)
            {
                bestHp = candidate.CurrentHp;
                best = candidate;
            }
        }

        if (best is null || !TryUseActionOnTarget(actionManager, def.ActionID, player, best, inQueueWindow))
        {
            return false;
        }

        recentTargetLocks[(def.ActionID, best.GameObjectID)] = now + TARGET_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecuteSeraphStrike
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              minTargetHpPercent,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat || !NeedsStatusRefresh(player, def.PrimaryStatusID, 0, SERAPH_REFRESH_SECONDS))
        {
            return false;
        }

        if (!TryFindHostileTarget(actionManager, def.ActionID, player, minTargetHpPercent, inQueueWindow, out var target))
        {
            return false;
        }

        if (!TryUseActionOnTarget(actionManager, def.ActionID, player, target, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + BUFF_APPLY_LOCK_MS;
        return true;
    }

    private static bool TryExecuteHostileCooldown
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              minTargetHpPercent,
        bool             inQueueWindow,
        bool             inCombat
    ) =>
        inCombat &&
        TryFindHostileTarget(actionManager, def.ActionID, player, minTargetHpPercent, inQueueWindow, out var target) &&
        TryUseActionOnTarget(actionManager, def.ActionID, player, target, inQueueWindow);

    private static bool TryExecuteHostileLowHp
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        int              maxTargetHpPercent,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat)
        {
            return false;
        }

        var maxRatio = maxTargetHpPercent / 100f;
        IBattleChara? best = null;
        var lowestRatio = maxRatio + 0.0001f;

        if (TargetManager.Target is IBattleChara selected &&
            IsValidHostileCandidate(actionManager, def.ActionID, player, selected, 0f, requireInCombat: false, inQueueWindow))
        {
            var ratio = (float)selected.CurrentHp / selected.MaxHp;
            if (ratio <= maxRatio)
            {
                return TryUseActionOnTarget(actionManager, def.ActionID, player, selected, inQueueWindow);
            }
        }

        foreach (var candidate in CombatCharacterSnapshot.BattleCharas)
        {
            if (!IsValidHostileCandidate(actionManager, def.ActionID, player, candidate, 0f, requireInCombat: true, inQueueWindow))
            {
                continue;
            }

            var ratio = (float)candidate.CurrentHp / candidate.MaxHp;
            if (ratio < lowestRatio)
            {
                lowestRatio = ratio;
                best = candidate;
            }
        }

        return best is not null && TryUseActionOnTarget(actionManager, def.ActionID, player, best, inQueueWindow);
    }

    private bool TryExecuteDispel
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (!inCombat)
        {
            return false;
        }

        if (TargetManager.Target is IBattleChara selected &&
            IsValidHostileCandidate(actionManager, def.ActionID, player, selected, 0f, requireInCombat: false, inQueueWindow) &&
            !IsTargetLocked(def.ActionID, selected.GameObjectID, now) &&
            HasDispellableEnemyBuff(selected) &&
            TryUseActionOnTarget(actionManager, def.ActionID, player, selected, inQueueWindow))
        {
            recentTargetLocks[(def.ActionID, selected.GameObjectID)] = now + DISPEL_TARGET_LOCK_MS;
            return true;
        }

        foreach (var candidate in CombatCharacterSnapshot.BattleCharas)
        {
            if (!IsValidHostileCandidate(actionManager, def.ActionID, player, candidate, 0f, requireInCombat: true, inQueueWindow) ||
                IsTargetLocked(def.ActionID, candidate.GameObjectID, now) ||
                !HasDispellableEnemyBuff(candidate))
            {
                continue;
            }

            if (TryUseActionOnTarget(actionManager, def.ActionID, player, candidate, inQueueWindow))
            {
                recentTargetLocks[(def.ActionID, candidate.GameObjectID)] = now + DISPEL_TARGET_LOCK_MS;
                return true;
            }
        }

        return false;
    }

    private bool TryExecuteMovementBuff
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        long             now,
        bool             inQueueWindow,
        bool             isMoving
    )
    {
        if (!isMoving || HasStatus(player, def.PrimaryStatusID))
        {
            return false;
        }

        if (!TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + BUFF_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecuteStealth
    (
        ActionManager*   actionManager,
        IPlayerCharacter player,
        LostActionDef    def,
        long             now,
        bool             inQueueWindow,
        bool             inCombat
    )
    {
        if (inCombat || HasStatus(player, def.PrimaryStatusID))
        {
            return false;
        }

        if (!TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + BUFF_APPLY_LOCK_MS;
        return true;
    }

    private bool TryExecutePerception
    (
        ActionManager* actionManager,
        LostActionDef  def,
        uint           territoryID,
        long           now,
        bool           inQueueWindow
    )
    {
        if (territoryID is not (TERRITORY_DELUBRUM_NORMAL or TERRITORY_DELUBRUM_SAVAGE))
        {
            return false;
        }

        if (!TryUseSelfAction(actionManager, def.ActionID, inQueueWindow))
        {
            return false;
        }

        recentSelfActionLocks[def.ActionID] = now + PERCEPTION_LOCK_MS;
        return true;
    }

    private static EquippedSlot ReadDutySlot
    (
        PublicContentBozja* bozja,
        ActionManager*      actionManager,
        int                 slotIndex
    )
    {
        var manager = bozja != null
            ? &((ContentDirector*)bozja)->DutyActionManager
            : DutyActionManager.GetInstanceIfReady();

        uint rawActionID = 0;
        byte curCharges = 0;
        byte maxCharges = 0;

        if (manager != null && slotIndex < manager->ActionId.Length)
        {
            rawActionID = manager->ActionId[slotIndex];
            if (slotIndex < manager->CurCharges.Length)
            {
                curCharges = manager->CurCharges[slotIndex];
                maxCharges = manager->MaxCharges[slotIndex];
            }
        }

        if (rawActionID == 0)
        {
            rawActionID = DutyActionManager.GetDutyActionId((ushort)slotIndex);
        }

        if (rawActionID == 0)
        {
            return new EquippedSlot(slotIndex, 0, 0, 0, null);
        }

        var adjustedID = actionManager->GetAdjustedActionId(rawActionID);
        if (!CatalogByActionID.TryGetValue(adjustedID, out var def))
        {
            CatalogByActionID.TryGetValue(rawActionID, out def);
        }

        var resolvedID = def?.ActionID ?? (adjustedID != 0 ? adjustedID : rawActionID);
        return new EquippedSlot(slotIndex, resolvedID, curCharges, maxCharges, def);
    }

    private static bool IsBozjaTerritory(uint territoryID) =>
        territoryID is TERRITORY_SOUTHERN_FRONT or TERRITORY_ZADNOR or TERRITORY_DELUBRUM_NORMAL or TERRITORY_DELUBRUM_SAVAGE;

    private static bool IsBlockedByCondition()
    {
        var condition = DalamudServices.Condition;
        return condition.IsBetweenAreas ||
               condition.IsOnMount ||
               condition[ConditionFlag.InFlight] ||
               condition[ConditionFlag.Unconscious] ||
               condition[ConditionFlag.OccupiedInCutSceneEvent] ||
               condition[ConditionFlag.WatchingCutscene] ||
               condition[ConditionFlag.WatchingCutscene78] ||
               condition[ConditionFlag.OccupiedInQuestEvent] ||
               condition[ConditionFlag.RolePlaying];
    }

    private static void ConsiderHealCandidate
    (
        ActionManager*    actionManager,
        uint              actionID,
        IPlayerCharacter  player,
        IBattleChara      candidate,
        bool              inQueueWindow,
        ref float         lowestRatio,
        ref IBattleChara? best
    )
    {
        if (candidate.IsDead || !candidate.IsTargetable || candidate.CurrentHp == 0 || candidate.MaxHp == 0)
        {
            return;
        }

        var ratio = (float)candidate.CurrentHp / candidate.MaxHp;
        if (ratio >= lowestRatio)
        {
            return;
        }

        if (!CanCastOnTarget(actionManager, actionID, player, candidate, inQueueWindow))
        {
            return;
        }

        lowestRatio = ratio;
        best = candidate;
    }

    private static bool HasQualifiedCombatEnemy
    (
        IPlayerCharacter player,
        int              minHpPercent
    )
    {
        var minRatio = minHpPercent / 100f;
        if (TargetManager.Target is IBattleChara selected &&
            !selected.IsDead &&
            selected.IsTargetable &&
            selected.CurrentHp > 0 &&
            selected.MaxHp > 0 &&
            IsEnemyBattleNPC(selected) &&
            !HasInvulnerableStatus(selected) &&
            (float)selected.CurrentHp / selected.MaxHp >= minRatio)
        {
            return true;
        }

        var maxDistSq = COMBAT_ENEMY_CHECK_RANGE * COMBAT_ENEMY_CHECK_RANGE;
        foreach (var candidate in CombatCharacterSnapshot.BattleCharas)
        {
            if (candidate.IsDead ||
                !candidate.IsTargetable ||
                candidate.CurrentHp == 0 ||
                candidate.MaxHp == 0 ||
                !IsEnemyBattleNPC(candidate) ||
                (candidate.StatusFlags & StatusFlags.InCombat) == 0 ||
                HasInvulnerableStatus(candidate))
            {
                continue;
            }

            if ((float)candidate.CurrentHp / candidate.MaxHp >= minRatio &&
                Vector3.DistanceSquared(player.Position, candidate.Position) <= maxDistSq)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasCombatEnemyWithStatus
    (
        IPlayerCharacter player,
        uint             statusID,
        float            maxDistance
    )
    {
        if (statusID == 0)
        {
            return false;
        }

        if (TargetManager.Target is IBattleChara selected &&
            !selected.IsDead &&
            IsEnemyBattleNPC(selected) &&
            HasStatus(selected, statusID))
        {
            return true;
        }

        var maxDistSq = maxDistance * maxDistance;
        foreach (var candidate in CombatCharacterSnapshot.BattleCharas)
        {
            if (candidate.IsDead ||
                !candidate.IsTargetable ||
                !IsEnemyBattleNPC(candidate) ||
                (candidate.StatusFlags & StatusFlags.InCombat) == 0)
            {
                continue;
            }

            if (Vector3.DistanceSquared(player.Position, candidate.Position) <= maxDistSq &&
                HasStatus(candidate, statusID))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindHostileTarget
    (
        ActionManager*   actionManager,
        uint             actionID,
        IPlayerCharacter player,
        int              minHpPercent,
        bool             inQueueWindow,
        out IBattleChara target
    )
    {
        target = null!;
        var minRatio = minHpPercent / 100f;

        if (TargetManager.Target is IBattleChara selected &&
            IsValidHostileCandidate(actionManager, actionID, player, selected, minRatio, requireInCombat: false, inQueueWindow))
        {
            target = selected;
            return true;
        }

        IBattleChara? best = null;
        uint bestHp = 0;
        foreach (var candidate in CombatCharacterSnapshot.BattleCharas)
        {
            if (!IsValidHostileCandidate(actionManager, actionID, player, candidate, minRatio, requireInCombat: true, inQueueWindow))
            {
                continue;
            }

            if (candidate.CurrentHp > bestHp)
            {
                bestHp = candidate.CurrentHp;
                best = candidate;
            }
        }

        if (best is null)
        {
            return false;
        }

        target = best;
        return true;
    }

    private static bool IsValidHostileCandidate
    (
        ActionManager*   actionManager,
        uint             actionID,
        IPlayerCharacter player,
        IBattleChara     candidate,
        float            minHpRatio,
        bool             requireInCombat,
        bool             inQueueWindow
    )
    {
        if (candidate.IsDead ||
            !candidate.IsTargetable ||
            candidate.CurrentHp == 0 ||
            candidate.MaxHp == 0 ||
            !IsEnemyBattleNPC(candidate))
        {
            return false;
        }

        if (requireInCombat && (candidate.StatusFlags & StatusFlags.InCombat) == 0)
        {
            return false;
        }

        if ((float)candidate.CurrentHp / candidate.MaxHp < minHpRatio ||
            HasInvulnerableStatus(candidate))
        {
            return false;
        }

        return CanCastOnTarget(actionManager, actionID, player, candidate, inQueueWindow);
    }

    private static bool HasIncomingTankBusterOrAoe(IPlayerCharacter player)
    {
        var combat = CombatDataCatalog.Current;
        foreach (var battleChara in CombatCharacterSnapshot.BattleCharas)
        {
            if (battleChara.IsDead ||
                !battleChara.IsCasting ||
                battleChara.IsCastInterruptible ||
                !IsEnemyBattleNPC(battleChara))
            {
                continue;
            }

            if (battleChara.TotalCastTime < MIN_THREAT_CAST_TOTAL_SECONDS)
            {
                continue;
            }

            var remaining = battleChara.TotalCastTime - battleChara.CurrentCastTime;
            if (remaining <= 0.05f || remaining > DEFENSE_SHIELD_WINDOW_SECONDS)
            {
                continue;
            }

            var castActionID = battleChara.CastActionID;
            if (castActionID == 0)
            {
                continue;
            }

            if (combat.IsAoeAction(castActionID) || combat.IsTankbusterAction(castActionID))
            {
                return true;
            }

            if (!LuminaGetter.TryGetRow<LuminaAction>(castActionID, out var action))
            {
                continue;
            }

            if (action.CastType is 2 or 5 or 7 &&
                action.EffectRange >= AOE_EFFECT_RANGE_THRESHOLD &&
                battleChara.TotalCastTime >= MIN_AOE_CAST_TOTAL_SECONDS)
            {
                return true;
            }

            if (battleChara.CastTargetObjectID == player.GameObjectID &&
                battleChara.TotalCastTime >= MIN_TANK_BUSTER_CAST_TOTAL_SECONDS &&
                action.CastType is 1 or 2 &&
                action.EffectRange <= TANK_BUSTER_MAX_EFFECT_RANGE)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasDispellableEnemyBuff(IBattleChara enemy)
    {
        var statuses = enemy.StatusList;
        for (var i = 0; i < statuses.Length; i++)
        {
            var addr = statuses.GetStatusAddress(i);
            if (addr == nint.Zero)
            {
                continue;
            }

            var statusID = ((FFXIVClientStructs.FFXIV.Client.Game.Status*)addr)->StatusId;
            if (statusID == 0)
            {
                continue;
            }

            if (IsKnownDispellableEnemyBuff(statusID))
            {
                return true;
            }

            if (LuminaGetter.TryGetRow<LuminaStatus>(statusID, out var row) &&
                row.StatusCategory == 1 &&
                row.CanDispel)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsKnownDispellableEnemyBuff(uint statusID) =>
        statusID is STATUS_ENEMY_ENAERO
            or STATUS_ENEMY_ON_FIRE
            or STATUS_ENEMY_TRUE_MOON_GUARD
            or STATUS_ENEMY_PHYS_DMG_UP
            or STATUS_ENEMY_MAGIC_DMG_UP
            or STATUS_ENEMY_ENTHUNDER;

    private static bool IsEnemyBattleNPC(IBattleChara actor) =>
        actor.ObjectKind == ObjectKind.BattleNpc &&
        actor.BattleNPCSubKind == BattleNpcSubKind.Combatant &&
        (actor.StatusFlags & StatusFlags.Hostile) != 0;

    private static bool NeedsStatusRefresh
    (
        IBattleChara actor,
        uint         primaryStatusID,
        uint         secondaryStatusID,
        float        refreshThresholdSeconds
    )
    {
        var statuses = actor.StatusList;
        for (var i = 0; i < statuses.Length; i++)
        {
            var addr = statuses.GetStatusAddress(i);
            if (addr == nint.Zero)
            {
                continue;
            }

            var status = (FFXIVClientStructs.FFXIV.Client.Game.Status*)addr;
            if (status->StatusId == primaryStatusID ||
                (secondaryStatusID != 0 && status->StatusId == secondaryStatusID))
            {
                // 永久状态（RemainingTime <= 0）视为持续有效，不触发补发。
                return status->RemainingTime > 0f && status->RemainingTime <= refreshThresholdSeconds;
            }
        }

        return true;
    }

    private static int GetStatusStacks
    (
        IBattleChara actor,
        uint         statusID
    )
    {
        var statuses = actor.StatusList;
        for (var i = 0; i < statuses.Length; i++)
        {
            var addr = statuses.GetStatusAddress(i);
            if (addr == nint.Zero)
            {
                continue;
            }

            var status = (FFXIVClientStructs.FFXIV.Client.Game.Status*)addr;
            if (status->StatusId == statusID)
            {
                return status->Param;
            }
        }

        return 0;
    }

    private static bool HasAnyBannerStatus(IPlayerCharacter player)
    {
        var statuses = player.StatusList;
        for (var i = 0; i < statuses.Length; i++)
        {
            var addr = statuses.GetStatusAddress(i);
            if (addr == nint.Zero)
            {
                continue;
            }

            uint statusID = ((FFXIVClientStructs.FFXIV.Client.Game.Status*)addr)->StatusId;
            if (statusID is STATUS_BANNER_NOBLE_ENDS
                or STATUS_BANNER_HONORED_SACRIFICE
                or STATUS_BANNER_TIRELESS_CONVICTION
                or STATUS_BANNER_FIRM_RESOLVE
                or STATUS_BANNER_SOLEMN_CLARITY
                or STATUS_BANNER_HONED_ACUITY
                or STATUS_BANNER_IRON_WALL
                or STATUS_BANNER_SELFLESS
                or STATUS_BANNER_GODSPEED)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAnyStatus
    (
        IBattleChara actor,
        uint         statusID1,
        uint         statusID2
    )
    {
        var statuses = actor.StatusList;
        for (var i = 0; i < statuses.Length; i++)
        {
            var addr = statuses.GetStatusAddress(i);
            if (addr == nint.Zero)
            {
                continue;
            }

            var statusID = ((FFXIVClientStructs.FFXIV.Client.Game.Status*)addr)->StatusId;
            if (statusID == statusID1 || (statusID2 != 0 && statusID == statusID2))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasStatus
    (
        IBattleChara actor,
        uint         statusID
    ) =>
        statusID != 0 && actor.StatusList.HasStatus(statusID);

    private static bool HasInvulnerableStatus(IBattleChara target)
    {
        var combat = CombatDataCatalog.Current;
        var statuses = target.StatusList;
        for (var i = 0; i < statuses.Length; i++)
        {
            var addr = statuses.GetStatusAddress(i);
            if (addr == nint.Zero)
            {
                continue;
            }

            var statusID = ((FFXIVClientStructs.FFXIV.Client.Game.Status*)addr)->StatusId;
            if (statusID != 0 && combat.IsInvincibleStatus(statusID))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsActionReadyToUse
    (
        ActionManager* actionManager,
        uint           actionID,
        ulong          targetID,
        bool           inQueueWindow
    )
    {
        var status = actionManager->GetActionStatus(
            ActionType.Action,
            actionID,
            targetID,
            checkRecastActive: true,
            checkCastingActive: !inQueueWindow);
        if (status == 0)
        {
            return true;
        }

        return inQueueWindow &&
               status == ACTION_STATUS_CAN_QUEUE &&
               actionManager->IsActionOffCooldown(ActionType.Action, actionID);
    }

    private static bool CanCastOnTarget
    (
        ActionManager*   actionManager,
        uint             actionID,
        IPlayerCharacter player,
        IBattleChara     target,
        bool             inQueueWindow
    )
    {
        var playerStruct = player.ToStruct();
        var targetStruct = target.ToStruct();
        if (playerStruct == null || targetStruct == null)
        {
            return false;
        }

        if (target.GameObjectID != player.GameObjectID)
        {
            if (!ActionManager.CanUseActionOnTarget(actionID, (GameObject*)targetStruct))
            {
                return false;
            }

            if (ActionManager.GetActionInRangeOrLoS(actionID, (GameObject*)playerStruct, (GameObject*)targetStruct) != 0)
            {
                return false;
            }
        }

        return IsActionReadyToUse(actionManager, actionID, target.GameObjectID, inQueueWindow);
    }

    private static bool TryUseSelfAction
    (
        ActionManager* actionManager,
        uint           actionID,
        bool           inQueueWindow
    ) =>
        IsActionReadyToUse(actionManager, actionID, DEFAULT_TARGET_ID, inQueueWindow) &&
        actionManager->UseAction(ActionType.Action, actionID);

    private static bool TryUseActionOnTarget
    (
        ActionManager*   actionManager,
        uint             actionID,
        IPlayerCharacter player,
        IBattleChara     target,
        bool             inQueueWindow
    ) =>
        CanCastOnTarget(actionManager, actionID, player, target, inQueueWindow) &&
        actionManager->UseAction(ActionType.Action, actionID, target.GameObjectID);

    private bool IsSelfLocked
    (
        uint actionID,
        long now
    ) =>
        recentSelfActionLocks.TryGetValue(actionID, out var lockedUntil) && now < lockedUntil;

    private bool IsTargetLocked
    (
        uint  actionID,
        ulong targetID,
        long  now
    ) =>
        recentTargetLocks.TryGetValue((actionID, targetID), out var lockedUntil) && now < lockedUntil;

    private void PruneExpiredLocks(long now)
    {
        if (recentSelfActionLocks.Count > 0)
        {
            staleSelfLockKeys.Clear();
            foreach (var pair in recentSelfActionLocks)
            {
                if (now >= pair.Value)
                {
                    staleSelfLockKeys.Add(pair.Key);
                }
            }

            foreach (var key in staleSelfLockKeys)
            {
                recentSelfActionLocks.Remove(key);
            }
        }

        if (recentTargetLocks.Count > 0)
        {
            staleTargetLockKeys.Clear();
            foreach (var pair in recentTargetLocks)
            {
                if (now >= pair.Value)
                {
                    staleTargetLockKeys.Add(pair.Key);
                }
            }

            foreach (var key in staleTargetLockKeys)
            {
                recentTargetLocks.Remove(key);
            }
        }
    }

    private void PruneDeadPartyEntries()
    {
        if (deadPartySince.Count == 0)
        {
            return;
        }

        staleDeadKeys.Clear();
        foreach (var trackedID in deadPartySince.Keys)
        {
            if (CombatCharacterSnapshot.Find(trackedID, 0) is not IBattleChara { IsDead: true })
            {
                staleDeadKeys.Add(trackedID);
            }
        }

        foreach (var staleID in staleDeadKeys)
        {
            deadPartySince.Remove(staleID);
        }
    }

    #region 常量

    private const int DUTY_SLOT_COUNT = 2;
    private const ulong DEFAULT_TARGET_ID = 0xE000_0000;
    private const uint ACTION_STATUS_CAN_QUEUE = 582;

    private const long GLOBAL_ACTION_THROTTLE_MS = 250;
    private const long HOLSTER_REPLENISH_LOCK_MS = 1_500;
    private const long BUFF_APPLY_LOCK_MS = 1_200;
    private const long FOCUS_APPLY_LOCK_MS = 1_000;
    private const long AOE_APPLY_LOCK_MS = 1_200;
    private const long TARGET_APPLY_LOCK_MS = 1_500;
    private const long RAISE_TARGET_LOCK_MS = 2_000;
    private const long DISPEL_TARGET_LOCK_MS = 4_000;
    private const long PERCEPTION_LOCK_MS = 10_000;

    private const float QUEUE_WINDOW_SECONDS = 0.5f;
    private const float REPLENISH_ANIMATION_LOCK_MAX = 0.05f;
    private const float DOT_REFRESH_SECONDS = 3.0f;
    private const float SERAPH_REFRESH_SECONDS = 2.0f;
    private const float FONT_OF_MAGIC_MIN_MP_RATIO = 0.30f;
    private const float COMBAT_ENEMY_CHECK_RANGE = 30f;
    private const float AVERSION_SCAN_RANGE = 30f;
    private const float AVERSION_AOE_RANGE = 10f;
    private const float FLARE_STAR_RANGE = 10f;
    private const float FULL_CURE_RADIUS = 15f;

    private const float DEFENSE_SHIELD_WINDOW_SECONDS = 5.0f;
    private const float MIN_THREAT_CAST_TOTAL_SECONDS = 1.5f;
    private const float MIN_AOE_CAST_TOTAL_SECONDS = 2.0f;
    private const float MIN_TANK_BUSTER_CAST_TOTAL_SECONDS = 2.2f;
    private const byte AOE_EFFECT_RANGE_THRESHOLD = 25;
    private const byte TANK_BUSTER_MAX_EFFECT_RANGE = 8;

    // 博兹雅系列区域 ID（南方博兹雅战线、扎杜诺尔高原、女王古殿普通/零式）。
    private const uint TERRITORY_SOUTHERN_FRONT = 920;
    private const uint TERRITORY_DELUBRUM_NORMAL = 936;
    private const uint TERRITORY_DELUBRUM_SAVAGE = 937;
    private const uint TERRITORY_ZADNOR = 975;

    private const uint ACTION_LOST_FONT_OF_MAGIC = 20715;

    // 通用与失传技能状态 ID（均核自 Status 实表）。
    private const uint STATUS_PARALYSIS = 17;
    private const uint STATUS_RAISE = 148;
    private const uint STATUS_STONESKIN = 151;
    private const uint STATUS_SWIFTCAST = 167;
    private const uint STATUS_ENEMY_ENAERO = 206;
    private const uint STATUS_BOOST = 1656;
    private const uint STATUS_SACRIFICE = 1743;

    private const uint STATUS_BANNER_NOBLE_ENDS = 2326;
    private const uint STATUS_BANNER_HONORED_SACRIFICE = 2327;
    private const uint STATUS_BANNER_TIRELESS_CONVICTION = 2328;
    private const uint STATUS_BANNER_FIRM_RESOLVE = 2329;
    private const uint STATUS_BANNER_SOLEMN_CLARITY = 2330;
    private const uint STATUS_BANNER_HONED_ACUITY = 2331;
    private const uint STATUS_LOST_FONT_OF_MAGIC = 2332;
    private const uint STATUS_LOST_PROTECT = 2333;
    private const uint STATUS_LOST_SHELL = 2334;
    private const uint STATUS_LOST_SWIFT = 2335;
    private const uint STATUS_LOST_STEALTH = 2336;
    private const uint STATUS_REFLECT = 2337;
    private const uint STATUS_LOST_SPELLFORGE = 2338;
    private const uint STATUS_LOST_STEELSTING = 2339;
    private const uint STATUS_LOST_BRAVERY = 2341;
    private const uint STATUS_LOST_MANAWALL = 2345;
    private const uint STATUS_LOST_FONT_OF_POWER = 2346;
    private const uint STATUS_BANNER_IRON_WALL = 2352;
    private const uint STATUS_BANNER_SELFLESS = 2353;
    private const uint STATUS_BANNER_GODSPEED = 2354;
    private const uint STATUS_RERAISE = 2355;
    private const uint STATUS_LOST_INCENSE = 2356;
    private const uint STATUS_PHYSICAL_AVERSION = 2369;
    private const uint STATUS_MAGICAL_AVERSION = 2370;

    private const uint STATUS_LOST_FLARE_STAR = 2440;
    private const uint STATUS_LOST_REND_ARMOR = 2441;
    private const uint STATUS_LOST_AETHERSHIELD = 2443;
    private const uint STATUS_LOST_DERVISH = 2444;
    private const uint STATUS_CLERIC_STANCE = 2484;

    private const uint STATUS_ENEMY_ON_FIRE = 2547;
    private const uint STATUS_ENEMY_TRUE_MOON_GUARD = 2554;
    private const uint STATUS_ENEMY_PHYS_DMG_UP = 2555;
    private const uint STATUS_ENEMY_MAGIC_DMG_UP = 2556;
    private const uint STATUS_ENEMY_ENTHUNDER = 2557;
    private const uint STATUS_LOST_BURST = 2558;
    private const uint STATUS_LOST_RAMPAGE = 2559;
    private const uint STATUS_LOST_CHAINSPELL = 2560;
    private const uint STATUS_LOST_PROTECT_II = 2561;
    private const uint STATUS_LOST_SHELL_II = 2562;
    private const uint STATUS_LOST_BUBBLE = 2563;
    private const uint STATUS_LOST_EXCELLENCE = 2564;
    private const uint STATUS_MEMORY_OF_THE_HERO = 2565;
    private const uint STATUS_LOST_BLOOD_RAGE = 2566;
    private const uint STATUS_BLOOD_RUSH = 2567;

    #endregion
}
