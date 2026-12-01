using System.Collections.Frozen;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using OmenTools;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Game;
using BattleNpcSubKind = FFXIVClientStructs.FFXIV.Client.Game.Object.BattleNpcSubKind;
using LuminaAction = Lumina.Excel.Sheets.Action;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class AutoUseVariantAction : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "Feature.AutoUseVariantAction.Title",
            ["Description"] = "Feature.AutoUseVariantAction.Description",
            ["Cure.Help"] = "Feature.AutoUseVariantAction.Cure.Help",
            ["SpiritDart.Help"] = "Feature.AutoUseVariantAction.SpiritDart.Help",
            ["Ultimatum.Help"] = "Feature.AutoUseVariantAction.Ultimatum.Help",
            ["Rampart.Help"] = "Feature.AutoUseVariantAction.Rampart.Help",
            ["EagleEyeShot.Help"] = "Feature.AutoUseVariantAction.EagleEyeShot.Help",
            ["Raise.Help"] = "Feature.AutoUseVariantAction.Raise.Help"
        });

    private readonly struct SlottedVariantActions
    {
        public uint CureActionID { get; init; }
        public uint SpiritDartActionID { get; init; }
        public uint UltimatumActionID { get; init; }
        public uint RampartActionID { get; init; }
        public uint EagleEyeShotActionID { get; init; }
        public uint RaiseActionID { get; init; }

        public bool HasAny =>
            CureActionID != 0 ||
            SpiritDartActionID != 0 ||
            UltimatumActionID != 0 ||
            RampartActionID != 0 ||
            EagleEyeShotActionID != 0 ||
            RaiseActionID != 0;
    }

    private readonly Settings config;
    private readonly Dictionary<ulong, long> recentSpiritDartTargets = [];
    private readonly Dictionary<ulong, long> recentRaiseTargets = [];
    private readonly Dictionary<ulong, long> deadPartySince = [];
    private readonly List<ulong> staleTargetKeys = [];
    private long nextGlobalActionAt;
    private long rampartLockUntil;
    private long ultimatumLockUntil;

    public AutoUseVariantAction(Settings config)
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
        // 每帧检查以捕捉法系读条/动画锁末段的原生动作队列窗口，非多变迷宫时首步即返回。
        if (!framework.Reg(OnUpdate))
        {
            throw new InvalidOperationException("Auto use variant action update registration failed.");
        }

        activation.OnStopping(() => framework.Unreg(OnUpdate));
    }

    private void ClearRuntimeState()
    {
        recentSpiritDartTargets.Clear();
        recentRaiseTargets.Clear();
        deadPartySince.Clear();
        staleTargetKeys.Clear();
        nextGlobalActionAt = 0;
        rampartLockUntil = 0;
        ultimatumLockUntil = 0;
    }

    private void OnUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        if (!DalamudServices.ClientState.IsLoggedIn ||
            DalamudServices.ObjectTable.LocalPlayer is not { IsDead: false } player ||
            IsBlockedByCondition())
        {
            return;
        }

        var actionManager = ActionManager.Instance();
        if (actionManager == null)
        {
            return;
        }

        var slotted = ResolveSlottedVariantActions(actionManager, player);
        if (!slotted.HasAny)
        {
            if (deadPartySince.Count > 0)
            {
                deadPartySince.Clear();
            }

            return;
        }

        var now = Environment.TickCount64;
        if (now < nextGlobalActionAt)
        {
            return;
        }

        // 允许在读条或动画锁剩余 <= 0.5 秒时利用游戏原生队列排入多变技能，避免被连续读条或 ACR 抢占窗口。
        var castRemaining = player.IsCasting ? MathF.Max(0f, player.TotalCastTime - player.CurrentCastTime) : 0f;
        if (castRemaining > QUEUE_WINDOW_SECONDS || actionManager->AnimationLock > QUEUE_WINDOW_SECONDS)
        {
            return;
        }

        var inQueueWindow = player.IsCasting || actionManager->AnimationLock > 0.01f;

        CombatCharacterSnapshot.Refresh();
        PruneExpiredTimestamps(recentSpiritDartTargets, now);
        PruneExpiredTimestamps(recentRaiseTargets, now);

        var inCombat = DalamudServices.Condition[ConditionFlag.InCombat];

        // 1. 遇到死刑、AOE 或自身血量低于 50% 且无盾时，优先补多变铁壁保命。
        if (inCombat &&
            slotted.RampartActionID != 0 &&
            config.EnableRampart &&
            now >= rampartLockUntil &&
            !HasActiveShield(player) &&
            (IsLowHpForRampart(player) || HasIncomingTankBusterOrAoe(player)) &&
            TryUseSelfAction(actionManager, slotted.RampartActionID, inQueueWindow))
        {
            rampartLockUntil = now + BUFF_APPLY_LOCK_MS;
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
            return;
        }

        // 2. 多变治疗：自身或射程内小队存活目标中最低血量低于阈值时释放。
        if (slotted.CureActionID != 0 &&
            config.EnableCure &&
            TryFindCureTarget(actionManager, slotted.CureActionID, player, inQueueWindow, out var cureTarget) &&
            TryUseActionOnTarget(actionManager, slotted.CureActionID, player, cureTarget, inQueueWindow))
        {
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
            return;
        }

        // 3. 多变复活 / 多变复活II：非移动且非读条状态下，对倒地超过延迟且无复活状态的队友释放。
        if (slotted.RaiseActionID != 0 &&
            config.EnableRaise &&
            !player.IsCasting &&
            !LocalPlayerState.Instance().IsMoving &&
            TryFindRaiseTarget(actionManager, slotted.RaiseActionID, player, now, inQueueWindow, out var raiseTarget) &&
            TryUseActionOnTarget(actionManager, slotted.RaiseActionID, player, raiseTarget, inQueueWindow))
        {
            recentRaiseTargets[raiseTarget.GameObjectID] = now + RAISE_TARGET_LOCK_MS;
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
            return;
        }

        if (!inCombat)
        {
            return;
        }

        // 4. 多变铁壁（常规补 Buff）：受伤减轻不存在或剩余时间不超过阈值时补发。
        if (slotted.RampartActionID != 0 &&
            config.EnableRampart &&
            now >= rampartLockUntil &&
            ShouldRefreshSelfStatus(player, STATUS_VARIANT_RAMPART, config.RampartRefreshSeconds) &&
            TryUseSelfAction(actionManager, slotted.RampartActionID, inQueueWindow))
        {
            rampartLockUntil = now + BUFF_APPLY_LOCK_MS;
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
            return;
        }

        // 5. 多变最后通牒：仇恨上升不存在或剩余时间不超过阈值且附近有战斗中敌对目标时补发。
        if (slotted.UltimatumActionID != 0 &&
            config.EnableUltimatum &&
            now >= ultimatumLockUntil &&
            ShouldRefreshSelfStatus(player, STATUS_VARIANT_ULTIMATUM, config.UltimatumRefreshSeconds) &&
            HasCombatEnemyNearby(player, ULTIMATUM_ENEMY_CHECK_RANGE) &&
            TryUseSelfAction(actionManager, slotted.UltimatumActionID, inQueueWindow))
        {
            ultimatumLockUntil = now + BUFF_APPLY_LOCK_MS;
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
            return;
        }

        // 6. 多变精神镖：目标血量不低于设定百分比且缺少我方 DOT 或剩余不足 2.5 秒时释放。
        if (slotted.SpiritDartActionID != 0 &&
            config.EnableSpiritDart &&
            TryFindSpiritDartTarget(actionManager, slotted.SpiritDartActionID, player, now, inQueueWindow, out var dartTarget) &&
            TryUseActionOnTarget(actionManager, slotted.SpiritDartActionID, player, dartTarget, inQueueWindow))
        {
            recentSpiritDartTargets[dartTarget.GameObjectID] = now + SPIRIT_DART_TARGET_LOCK_MS;
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
            return;
        }

        // 7. 多变锐眼追击：冷却结束且目标血量不低于设定百分比时立即释放。
        if (slotted.EagleEyeShotActionID != 0 &&
            config.EnableEagleEyeShot &&
            TryFindHostileTarget(actionManager, slotted.EagleEyeShotActionID, player, config.EagleEyeShotMinTargetHpPercent, inQueueWindow, out var eagleTarget) &&
            TryUseActionOnTarget(actionManager, slotted.EagleEyeShotActionID, player, eagleTarget, inQueueWindow))
        {
            nextGlobalActionAt = now + GLOBAL_ACTION_THROTTLE_MS;
        }
    }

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

    private static SlottedVariantActions ResolveSlottedVariantActions
    (
        ActionManager*   actionManager,
        IPlayerCharacter player
    )
    {
        uint cureID = 0;
        uint spiritDartID = 0;
        uint ultimatumID = 0;
        uint rampartID = 0;
        uint eagleEyeShotID = 0;
        uint raiseID = 0;

        void RecordAction(uint rawID)
        {
            if (rawID == 0)
            {
                return;
            }

            var adjustedID = actionManager->GetAdjustedActionId(rawID);
            var resolvedID = IsVariantActionID(adjustedID) ? adjustedID : rawID;
            switch (resolvedID)
            {
                case ACTION_VARIANT_CURE_SILDIN or ACTION_VARIANT_CURE_ROKKON or ACTION_VARIANT_CURE_MERCHANT:
                    cureID = resolvedID;
                    break;
                case ACTION_VARIANT_SPIRIT_DART_SILDIN or ACTION_VARIANT_SPIRIT_DART_ROKKON or ACTION_VARIANT_SPIRIT_DART_MERCHANT:
                    spiritDartID = resolvedID;
                    break;
                case ACTION_VARIANT_ULTIMATUM:
                    ultimatumID = resolvedID;
                    break;
                case ACTION_VARIANT_RAMPART_SILDIN or ACTION_VARIANT_RAMPART_ROKKON or ACTION_VARIANT_RAMPART_MERCHANT:
                    rampartID = resolvedID;
                    break;
                case ACTION_VARIANT_EAGLE_EYE_SHOT:
                    eagleEyeShotID = resolvedID;
                    break;
                case ACTION_VARIANT_RAISE or ACTION_VARIANT_RAISE_II:
                    raiseID = resolvedID;
                    break;
            }
        }

        // 1. 直接扫描 5 个任务技能槽位（不依赖 ActionsPresent，避免特殊副本假阴性）。
        try
        {
            for (ushort slot = 0; slot < MAX_DUTY_ACTION_SLOTS; slot++)
            {
                RecordAction(DutyActionManager.GetDutyActionId(slot));
            }
        }
        catch
        {
        }

        // 2. 补充扫描 DutyActionManager 实例数组。
        try
        {
            var manager = DutyActionManager.GetInstanceIfReady();
            if (manager != null)
            {
                for (var slot = 0; slot < MAX_DUTY_ACTION_SLOTS; slot++)
                {
                    RecordAction(manager->ActionId[slot]);
                }
            }
        }
        catch
        {
        }

        // 3. 兜底根据玩家身上的「设置多变XX」状态与当前副本区域解析，确保即使槽位接口失效也能识别。
        var territoryID = DalamudServices.ClientState.TerritoryType;
        foreach (var status in player.StatusList)
        {
            switch (status.StatusID)
            {
                case STATUS_VARIANT_CURE_SET when cureID == 0:
                    cureID = ResolveTerritoryCureID(territoryID);
                    break;
                case STATUS_VARIANT_ULTIMATUM_SET when ultimatumID == 0:
                    ultimatumID = ACTION_VARIANT_ULTIMATUM;
                    break;
                case STATUS_VARIANT_RAISE_SET when raiseID == 0:
                    raiseID = ACTION_VARIANT_RAISE;
                    break;
                case STATUS_VARIANT_SPIRIT_DART_SET when spiritDartID == 0:
                    spiritDartID = ResolveTerritorySpiritDartID(territoryID);
                    break;
                case STATUS_VARIANT_RAMPART_SET when rampartID == 0:
                    rampartID = ResolveTerritoryRampartID(territoryID);
                    break;
                case STATUS_VARIANT_EAGLE_EYE_SET when eagleEyeShotID == 0:
                    eagleEyeShotID = ACTION_VARIANT_EAGLE_EYE_SHOT;
                    break;
            }
        }

        return new SlottedVariantActions
        {
            CureActionID = cureID,
            SpiritDartActionID = spiritDartID,
            UltimatumActionID = ultimatumID,
            RampartActionID = rampartID,
            EagleEyeShotActionID = eagleEyeShotID,
            RaiseActionID = raiseID
        };
    }

    private static bool IsVariantActionID(uint actionID) =>
        actionID is ACTION_VARIANT_CURE_SILDIN or ACTION_VARIANT_CURE_ROKKON or ACTION_VARIANT_CURE_MERCHANT
            or ACTION_VARIANT_SPIRIT_DART_SILDIN or ACTION_VARIANT_SPIRIT_DART_ROKKON or ACTION_VARIANT_SPIRIT_DART_MERCHANT
            or ACTION_VARIANT_ULTIMATUM
            or ACTION_VARIANT_RAMPART_SILDIN or ACTION_VARIANT_RAMPART_ROKKON or ACTION_VARIANT_RAMPART_MERCHANT
            or ACTION_VARIANT_EAGLE_EYE_SHOT
            or ACTION_VARIANT_RAISE or ACTION_VARIANT_RAISE_II;

    private static uint ResolveTerritoryCureID(uint territoryID) =>
        territoryID switch
        {
            TERRITORY_SILDIN => ACTION_VARIANT_CURE_SILDIN,
            TERRITORY_ROKKON or TERRITORY_ALOALO => ACTION_VARIANT_CURE_ROKKON,
            _ => ACTION_VARIANT_CURE_MERCHANT
        };

    private static uint ResolveTerritorySpiritDartID(uint territoryID) =>
        territoryID switch
        {
            TERRITORY_SILDIN => ACTION_VARIANT_SPIRIT_DART_SILDIN,
            TERRITORY_ROKKON or TERRITORY_ALOALO => ACTION_VARIANT_SPIRIT_DART_ROKKON,
            _ => ACTION_VARIANT_SPIRIT_DART_MERCHANT
        };

    private static uint ResolveTerritoryRampartID(uint territoryID) =>
        territoryID switch
        {
            TERRITORY_SILDIN => ACTION_VARIANT_RAMPART_SILDIN,
            TERRITORY_ROKKON or TERRITORY_ALOALO => ACTION_VARIANT_RAMPART_ROKKON,
            _ => ACTION_VARIANT_RAMPART_MERCHANT
        };

    private bool TryFindCureTarget
    (
        ActionManager*   actionManager,
        uint             actionID,
        IPlayerCharacter player,
        bool             inQueueWindow,
        out IBattleChara target
    )
    {
        target = null!;
        var thresholdRatio = config.CureHpThreshold / 100f;
        var lowestRatio = thresholdRatio;
        IBattleChara? best = null;

        ConsiderCureCandidate(actionManager, actionID, player, player, inQueueWindow, ref lowestRatio, ref best);

        foreach (var member in DalamudServices.PartyList)
        {
            if (member?.GameObject is not { } partyObject ||
                partyObject.GameObjectId == player.GameObjectID ||
                CombatCharacterSnapshot.Find(partyObject.GameObjectId, partyObject.EntityId) is not IBattleChara ally)
            {
                continue;
            }

            ConsiderCureCandidate(actionManager, actionID, player, ally, inQueueWindow, ref lowestRatio, ref best);
        }

        if (best is null)
        {
            return false;
        }

        target = best;
        return true;
    }

    private static void ConsiderCureCandidate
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

    private bool TryFindRaiseTarget
    (
        ActionManager*   actionManager,
        uint             actionID,
        IPlayerCharacter player,
        long             now,
        bool             inQueueWindow,
        out IBattleChara target
    )
    {
        target = null!;
        var delayMs = config.RaiseDelaySeconds * 1000L;
        IBattleChara? best = null;
        var earliestDeadAt = long.MaxValue;
        staleTargetKeys.Clear();

        foreach (var member in DalamudServices.PartyList)
        {
            if (member?.GameObject is not { } partyObject ||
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
                recentRaiseTargets.ContainsKey(ally.GameObjectID) ||
                !ally.IsTargetable ||
                HasStatus(ally, STATUS_RAISE) ||
                !CanCastOnTarget(actionManager, actionID, player, ally, inQueueWindow))
            {
                continue;
            }

            if (deadSince < earliestDeadAt)
            {
                earliestDeadAt = deadSince;
                best = ally;
            }
        }

        foreach (var trackedID in deadPartySince.Keys)
        {
            if (CombatCharacterSnapshot.Find(trackedID, 0) is not IBattleChara { IsDead: true })
            {
                staleTargetKeys.Add(trackedID);
            }
        }

        foreach (var staleID in staleTargetKeys)
        {
            deadPartySince.Remove(staleID);
        }

        if (best is null)
        {
            return false;
        }

        target = best;
        return true;
    }

    private bool TryFindSpiritDartTarget
    (
        ActionManager*   actionManager,
        uint             actionID,
        IPlayerCharacter player,
        long             now,
        bool             inQueueWindow,
        out IBattleChara target
    )
    {
        target = null!;
        var minRatio = config.SpiritDartMinTargetHpPercent / 100f;

        if (TargetManager.Target is IBattleChara selected &&
            IsValidHostileCandidate(actionManager, actionID, player, selected, minRatio, requireInCombat: false, inQueueWindow) &&
            NeedsSpiritDart(selected, player.EntityID, now))
        {
            target = selected;
            return true;
        }

        IBattleChara? best = null;
        uint bestHp = 0;
        foreach (var candidate in CombatCharacterSnapshot.BattleCharas)
        {
            if (!IsValidHostileCandidate(actionManager, actionID, player, candidate, minRatio, requireInCombat: true, inQueueWindow) ||
                !NeedsSpiritDart(candidate, player.EntityID, now))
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

        var hpRatio = (float)candidate.CurrentHp / candidate.MaxHp;
        if (hpRatio < minHpRatio)
        {
            return false;
        }

        if (HasInvulnerableStatus(candidate))
        {
            return false;
        }

        return CanCastOnTarget(actionManager, actionID, player, candidate, inQueueWindow);
    }

    private bool NeedsSpiritDart
    (
        IBattleChara target,
        uint         playerEntityID,
        long         now
    )
    {
        if (recentSpiritDartTargets.TryGetValue(target.GameObjectID, out var lockedUntil) && now < lockedUntil)
        {
            return false;
        }

        foreach (var status in target.StatusList)
        {
            if (status.StatusID == STATUS_VARIANT_SPIRIT_DART &&
                status.SourceID == playerEntityID)
            {
                return status.RemainingTime <= SPIRIT_DART_REFRESH_SECONDS;
            }
        }

        return true;
    }

    private static bool ShouldRefreshSelfStatus
    (
        IPlayerCharacter player,
        uint             statusID,
        int              refreshThresholdSeconds
    )
    {
        foreach (var status in player.StatusList)
        {
            if (status.StatusID == statusID)
            {
                return status.RemainingTime <= refreshThresholdSeconds;
            }
        }

        return true;
    }

    private static bool HasActiveShield(IPlayerCharacter player) =>
        player.ShieldPercentage > 0 || HasStatus(player, STATUS_VARIANT_RAMPART_BARRIER);

    private static bool IsLowHpForRampart(IPlayerCharacter player) =>
        player.MaxHp > 0 && (float)player.CurrentHp / player.MaxHp < RAMPART_EMERGENCY_HP_RATIO;

    private static bool HasIncomingTankBusterOrAoe(IPlayerCharacter player)
    {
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
            if (remaining <= 0.05f || remaining > RAMPART_SHIELD_WINDOW_SECONDS)
            {
                continue;
            }

            var castActionID = battleChara.CastActionID;
            if (castActionID == 0)
            {
                continue;
            }

            if (KnownVariantThreatActions.Contains(castActionID))
            {
                return true;
            }

            if (!LuminaGetter.TryGetRow<LuminaAction>(castActionID, out var action))
            {
                continue;
            }

            // 通用全屏 / 大范围 AOE 读条判定（圆形或扇形/直线大范围且读条 >= 2 秒）。
            if (action.CastType is 2 or 5 or 7 &&
                action.EffectRange >= AOE_EFFECT_RANGE_THRESHOLD &&
                battleChara.TotalCastTime >= MIN_AOE_CAST_TOTAL_SECONDS)
            {
                return true;
            }

            // 通用死刑读条判定：明确点名本地玩家的不可打断单体/小范围高威胁读条。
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

    private static bool HasCombatEnemyNearby
    (
        IPlayerCharacter player,
        float            maxDistance
    )
    {
        var maxDistanceSq = maxDistance * maxDistance;
        foreach (var battleChara in CombatCharacterSnapshot.BattleCharas)
        {
            if (battleChara.IsDead ||
                !battleChara.IsTargetable ||
                !IsEnemyBattleNPC(battleChara) ||
                (battleChara.StatusFlags & StatusFlags.InCombat) == 0)
            {
                continue;
            }

            if (Vector3.DistanceSquared(player.Position, battleChara.Position) <= maxDistanceSq)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsEnemyBattleNPC(IBattleChara actor) =>
        actor.ObjectKind == ObjectKind.BattleNpc &&
        actor.BattleNPCSubKind == BattleNpcSubKind.Combatant &&
        (actor.StatusFlags & StatusFlags.Hostile) != 0;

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

        // 582 表示动作可进入客户端预输入队列；额外确认复唱已就绪且层数充足。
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
        actionManager->UseAction(ActionType.Action, actionID, DEFAULT_TARGET_ID);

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

    private static bool HasStatus
    (
        IBattleChara target,
        uint         statusID
    )
    {
        foreach (var status in target.StatusList)
        {
            if (status.StatusID == statusID)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasInvulnerableStatus(IBattleChara target)
    {
        foreach (var status in target.StatusList)
        {
            if (InvulnerableStatuses.Contains(status.StatusID))
            {
                return true;
            }
        }

        return false;
    }

    private void PruneExpiredTimestamps
    (
        Dictionary<ulong, long> table,
        long                    now
    )
    {
        if (table.Count == 0)
        {
            return;
        }

        staleTargetKeys.Clear();
        foreach (var pair in table)
        {
            if (now >= pair.Value)
            {
                staleTargetKeys.Add(pair.Key);
            }
        }

        foreach (var key in staleTargetKeys)
        {
            table.Remove(key);
        }
    }

    #region 常量

    private const int MAX_DUTY_ACTION_SLOTS = 5;
    private const ulong DEFAULT_TARGET_ID = 0xE000_0000;
    private const uint ACTION_STATUS_CAN_QUEUE = 582;
    private const long GLOBAL_ACTION_THROTTLE_MS = 250;
    private const long BUFF_APPLY_LOCK_MS = 1_200;
    private const long SPIRIT_DART_TARGET_LOCK_MS = 1_500;
    private const long RAISE_TARGET_LOCK_MS = 2_000;
    private const float QUEUE_WINDOW_SECONDS = 0.5f;
    private const float SPIRIT_DART_REFRESH_SECONDS = 3.0f;
    private const float RAMPART_EMERGENCY_HP_RATIO = 0.5f;
    private const float RAMPART_SHIELD_WINDOW_SECONDS = 5.0f;
    private const float MIN_THREAT_CAST_TOTAL_SECONDS = 1.5f;
    private const float MIN_AOE_CAST_TOTAL_SECONDS = 2.0f;
    private const float MIN_TANK_BUSTER_CAST_TOTAL_SECONDS = 2.2f;
    private const byte AOE_EFFECT_RANGE_THRESHOLD = 25;
    private const byte TANK_BUSTER_MAX_EFFECT_RANGE = 8;
    private const float ULTIMATUM_ENEMY_CHECK_RANGE = 15f;

    // 多变迷宫区域 ID（用于槽位接口不可用时兜底映射）。
    private const uint TERRITORY_SILDIN = 1069;
    private const uint TERRITORY_ROKKON = 1137;
    private const uint TERRITORY_ALOALO = 1176;

    // 多变技能 Action ID（覆盖希拉狄哈水道、六根山、阿罗阿罗岛、商客奇谭/深读商客奇谭）。
    internal const uint ACTION_VARIANT_CURE_SILDIN = 29729;
    internal const uint ACTION_VARIANT_ULTIMATUM = 29730;
    internal const uint ACTION_VARIANT_RAISE = 29731;
    internal const uint ACTION_VARIANT_SPIRIT_DART_SILDIN = 29732;
    internal const uint ACTION_VARIANT_RAMPART_SILDIN = 29733;
    internal const uint ACTION_VARIANT_RAISE_II = 29734;
    internal const uint ACTION_VARIANT_CURE_ROKKON = 33862;
    internal const uint ACTION_VARIANT_SPIRIT_DART_ROKKON = 33863;
    internal const uint ACTION_VARIANT_RAMPART_ROKKON = 33864;
    internal const uint ACTION_VARIANT_CURE_MERCHANT = 46939;
    internal const uint ACTION_VARIANT_SPIRIT_DART_MERCHANT = 46940;
    internal const uint ACTION_VARIANT_RAMPART_MERCHANT = 46941;
    internal const uint ACTION_VARIANT_EAGLE_EYE_SHOT = 46942;

    // 装备多变技能时的常驻设置状态 ID。
    private const uint STATUS_VARIANT_CURE_SET = 3565;
    private const uint STATUS_VARIANT_ULTIMATUM_SET = 3566;
    private const uint STATUS_VARIANT_RAISE_SET = 3567;
    private const uint STATUS_VARIANT_SPIRIT_DART_SET = 3568;
    private const uint STATUS_VARIANT_RAMPART_SET = 3569;
    private const uint STATUS_VARIANT_EAGLE_EYE_SET = 4892;

    // 多变技能施加的状态 ID。
    private const uint STATUS_RAISE = 148;
    private const uint STATUS_VARIANT_ULTIMATUM = 3358;
    private const uint STATUS_VARIANT_SPIRIT_DART = 3359;
    private const uint STATUS_VARIANT_RAMPART = 3360;
    private const uint STATUS_VARIANT_RAMPART_BARRIER = 3405;

    // 已知多变迷宫全屏 AOE / 死刑技能集合（补充通用结构特征，覆盖脚本型或无明显范围参数的读条）。
    private static readonly FrozenSet<uint> KnownVariantThreatActions = new uint[]
    {
        30134, 30206, 33445, 33490, 35695, 35715,
        45489, 45515, 45764, 46295, 46376, 46638, 46644
    }.ToFrozenSet();

    // 常见敌方无敌状态，避免对无敌目标浪费精神镖与锐眼追击。
    private static readonly FrozenSet<uint> InvulnerableStatuses = new uint[]
    {
        325, 394, 529, 656, 671, 775, 776, 969, 981,
        1570, 1697, 1829, 1936, 2413, 3039, 3052, 3054
    }.ToFrozenSet();

    #endregion
}
