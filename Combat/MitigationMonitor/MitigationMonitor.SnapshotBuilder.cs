using System.Collections.Frozen;
using System.Globalization;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using OmenTools;
using OmenTools.Info.Game;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Combat;
using OmniToolbox.Game;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaStatus = Lumina.Excel.Sheets.Status;
using IBattleChara = OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds.IBattleChara;
using ICharacter = OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds.ICharacter;
using IGameObject = OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds.IGameObject;
using static OmniToolbox.TreePublic.MitigationMonitor;

namespace OmniToolbox.TreePublic;

public sealed partial class MitigationMonitor
{
    internal sealed unsafe class MitigationSnapshotBuilder
    {
        private static readonly TimeSpan SacredSoilDuration = TimeSpan.FromSeconds(15);

        // 所有百分比减伤（含敌方降伤弱化与 100% 格挡/招架类状态）；纯护盾与血量上限增益维护在 AlwaysShowStatusIDs，避免重复冲突。
        internal static readonly FrozenDictionary<uint, MitigationDefinition> MitigationByStatusID =
            new MitigationDefinition[]
            {
                // 职能与防护职业
                new(1191, 20, 20, 20), new(1193, 10, 10, 10),
                new(74, 30, 30, 30), new(3829, 40, 40, 40), new(1856, 15, 15, 15),
                new(2674, 15, 15, 15), new(2675, 15, 15, 15), new(1174, 10, 10, 10),
                new(1175, 20, 20, 0), new(1176, 15, 15, 15), new(77, 20, 20, 0),
                new(82, 100, 100, 100),
                new(89, 30, 30, 30), new(3832, 40, 40, 40), new(735, 10, 10, 10),
                new(2678, 10, 10, 10), new(2679, 10, 10, 10), new(1858, 10, 10, 10),
                new(746, 10, 20, 0), new(747, 30, 30, 30), new(3835, 40, 40, 40),
                new(1894, 5, 10, 0), new(2682, 10, 10, 10),
                new(1832, 10, 10, 10), new(1834, 30, 30, 30), new(3838, 40, 40, 40),
                new(1836, 100, 100, 100), new(1839, 5, 10, 0), new(1840, 15, 15, 15),
                new(2683, 15, 15, 15), new(2684, 15, 15, 15),

                // 治疗职业
                new(1219, 10, 10, 10), new(1873, 10, 10, 10), new(2708, 15, 15, 15),
                new(299, 10, 10, 10), new(317, 0, 5, 0), new(1875, 0, 5, 0),
                new(2711, 10, 10, 10),
                new(849, 10, 10, 10), new(2717, 10, 10, 10), new(3890, 10, 10, 10),
                new(3896, 10, 10, 10),
                new(2618, 10, 10, 10), new(2619, 10, 10, 10), new(3003, 10, 10, 10),

                // 近战、远敏与法系
                new(1195, 10, 5, 0), new(1203, 5, 10, 0), new(860, 10, 10, 10),
                new(1179, 20, 20, 20), new(1232, 10, 10, 10), new(3853, 10, 10, 10),
                new(3854, 10, 10, 10), new(1934, 15, 15, 15), new(1951, 15, 15, 15),
                new(1826, 15, 15, 15), new(2707, 0, 10, 0),

                // 防护极限技
                new(194, 20, 20, 20), new(195, 40, 40, 40), new(196, 80, 80, 80),
                new(863, 80, 80, 80), new(864, 80, 80, 80), new(1931, 80, 80, 80),

                // 青魔道士与驯兽师
                new(1715, 10, 10, 10), new(2115, 0, 10, 0), new(3642, 10, 0, 0),
                new(1719, 40, 40, 40), new(1722, 90, 90, 90), new(2496, 20, 20, 20),
                new(2500, 20, 20, 20), new(2119, 5, 5, 5), new(3638, 50, 0, 0),
                new(3639, 0, 50, 0),
                new(4620, 20, 20, 0), new(4621, 25, 0, 0), new(4622, 10, 10, 10),

                // 多变迷宫、深层迷宫、新月岛、博兹雅与优雷卡
                new(3360, 20, 20, 20),
                new(1100, 40, 40, 40), new(1585, 10, 10, 10), new(3491, 10, 10, 10),
                new(1567, 100, 100, 100), new(4723, 100, 100, 100),
                new(4231, 60, 60, 60), new(4233, 10, 10, 10), new(4234, 100, 100, 100),
                new(4238, 15, 0, 0), new(4245, 100, 0, 0), new(4249, 10, 10, 10),
                new(4259, 0, 10, 0), new(4264, 10, 10, 10), new(4279, 10, 0, 0),
                new(4792, 50, 50, 50), new(4801, 40, 40, 40), new(4802, 10, 10, 10),
                new(5316, 0, 100, 0), new(5317, 99, 99, 99), new(5318, 60, 60, 60),
                new(5321, 20, 20, 20),
                new(2333, 10, 0, 0), new(2334, 0, 10, 0), new(2561, 15, 0, 0),
                new(2562, 0, 15, 0), new(2345, 90, 90, 90), new(2352, 30, 30, 30),
                new(2356, 20, 20, 20), new(2443, 30, 30, 30), new(2564, 100, 100, 100),
                new(2565, 10, 10, 10), new(2566, 5, 5, 5),
                new(1633, 80, 80, 80), new(1634, 45, 45, 45), new(1739, 0, 22, 0),
                new(1742, 64, 64, 64), new(1642, 22, 0, 0), new(1643, 0, 22, 0),
                new(1647, 50, 0, 0), new(1648, 0, 50, 0)
            }.ToFrozenDictionary(static definition => definition.StatusID);

        internal static readonly FrozenSet<uint> SourceDebuffStatusIDs = new uint[]
        {
            1193, 1195, 1203, 860,
            1715, 2115, 3642, 4622,
            4259, 4264, 4279, 4801, 4802, 5317
        }.ToFrozenSet();

        internal static readonly FrozenSet<uint> AlwaysShowStatusIDs = new uint[]
        {
            // 防护、治疗与进攻职业护盾 / 血量上限 / 保命类状态
            3830, 1362, 87, 1457, 409, 2680, 1178, 810, 811, 3255, 1898,
            1218, 3903, 297, 1918, 1917, 2710, 1889, 3892, 1921,
            2607, 2608, 2609, 3365, 2612, 2613,
            2697, 488, 168, 2702, 2596, 2597, 3686, 3687,

            // 青魔道士、驯兽师、多变迷宫、深层迷宫、新月岛、博兹雅与优雷卡护盾 / 血量上限 / 保命类状态
            2114, 2120, 4623, 3405, 1093, 4584,
            4243, 4246, 4253, 4275, 4788, 4800, 5319, 5320, 5326,
            151, 2563, 1641
        }.ToFrozenSet();

        private readonly Dictionary<uint, ActionDisplayInfo> actionCache              = [];
        private readonly Dictionary<uint, StatusDisplayInfo> statusCache              = [];
        private readonly HashSet<uint>                       activeSacredSoilTargets  = [];
        private readonly Dictionary<uint, DateTime>          sacredSoilUntilUTC       = [];
        private readonly List<uint>                          expiredSacredSoilTargets = new(8);
        private readonly List<ActiveMitigation>              mitigationBuilder        = new(16);
        private readonly HashSet<ulong>                      seenStatusKeys           = [];

        public void RefreshRuntime(DateTime now)
        {
            expiredSacredSoilTargets.Clear();
            foreach (var entry in sacredSoilUntilUTC)
            {
                if (entry.Value <= now && !activeSacredSoilTargets.Contains(entry.Key))
                {
                    expiredSacredSoilTargets.Add(entry.Key);
                }
            }

            foreach (var entityId in expiredSacredSoilTargets)
            {
                sacredSoilUntilUTC.Remove(entityId);
            }
        }

        public void RefreshTarget
        (
            IBattleChara? target,
            IGameObject   targetObject,
            DateTime      now
        )
        {
            if (target == null)
            {
                return;
            }

            var found = false;
            foreach (var status in target.ToBCStruct()->StatusManager.Status)
            {
                if (status.StatusId == SACRED_SOIL_STATUS_ID)
                {
                    found = true;
                    break;
                }
            }

            if (found)
            {
                StartSacredSoil(targetObject.EntityID, now);
            }
            else
            {
                activeSacredSoilTargets.Remove(targetObject.EntityID);
            }
        }

        public void StartSacredSoil
        (
            uint     targetEntityID,
            DateTime now
        )
        {
            if (targetEntityID != 0 && activeSacredSoilTargets.Add(targetEntityID))
            {
                sacredSoilUntilUTC[targetEntityID] = now + SacredSoilDuration;
            }
        }

        public ActionDisplayInfo GetActionInfo(uint actionID)
        {
            if (actionCache.TryGetValue(actionID, out var cached))
            {
                return cached;
            }

            var info = LuminaGetter.TryGetRow<LuminaAction>(actionID, out var row)
                ? new ActionDisplayInfo(row.Name.ToString())
                : new ActionDisplayInfo(actionID.ToString(CultureInfo.InvariantCulture));
            actionCache[actionID] = info;
            return info;
        }

        public DamageActionDisplay ResolveDamageAction
        (
            uint              actionID,
            ActionDisplayInfo action,
            IBattleChara?     target,
            IGameObject       source
        )
        {
            if (actionID != 0 && !string.IsNullOrWhiteSpace(action.Name) && action.Name != "0")
            {
                return new(action.Name, DamageSourceKind.Skill);
            }

            return TryGetDamageOverTimeStatus(target, source, out var dotStatus)
                ? new(dotStatus.Name, DamageSourceKind.Dot)
                : new(OmniLoc.Get("Feature.MitigationMonitor.Action.AutoAttack"), DamageSourceKind.AutoAttack);
        }

        public ActiveMitigation[] Build
        (
            IBattleChara? target,
            IBattleChara  source,
            IGameObject   targetObject,
            DamageKind    damageKind,
            bool          blocked,
            bool          parried,
            DateTime      now
        )
        {
            mitigationBuilder.Clear();
            seenStatusKeys.Clear();
            var blockMitigationCounted = false;
            if (target != null)
            {
                CollectStatuses(
                    target,
                    target,
                    targetObject,
                    damageKind,
                    blocked,
                    parried,
                    MitigationStatusSourceKind.Target,
                    now,
                    ref blockMitigationCounted);
            }

            CollectStatuses(
                source,
                target,
                targetObject,
                damageKind,
                blocked,
                parried,
                MitigationStatusSourceKind.CurrentSource,
                now,
                ref blockMitigationCounted);

            mitigationBuilder.Sort(static (left, right) => left.Category.CompareTo(right.Category));
            return mitigationBuilder.Count == 0 ? [] : mitigationBuilder.ToArray();
        }

        public float CalculateMitigationPercent(ReadOnlySpan<ActiveMitigation> statuses)
        {
            var factor = 1f;
            foreach (var status in statuses)
            {
                if (status.AffectsPercent)
                {
                    factor *= 1f - Math.Clamp(status.Value, 0, 100) / 100f;
                }
            }

            return (1f - factor) * 100f;
        }

        public void ClearTargetWindows()
        {
            activeSacredSoilTargets.Clear();
            sacredSoilUntilUTC.Clear();
        }

        public void ClearRuntime()
        {
            expiredSacredSoilTargets.Clear();
            mitigationBuilder.Clear();
            seenStatusKeys.Clear();
            ClearTargetWindows();
        }

        private void CollectStatuses
        (
            IBattleChara               statusOwner,
            IBattleChara?              targetBattleChara,
            IGameObject                target,
            DamageKind                 damageKind,
            bool                       blocked,
            bool                       parried,
            MitigationStatusSourceKind sourceKind,
            DateTime                   now,
            ref bool                   blockMitigationCounted
        )
        {
            foreach (var status in statusOwner.ToBCStruct()->StatusManager.Status)
            {
                if (status.StatusId != 0)
                {
                    CollectStatus(
                        status.StatusId,
                        status.SourceObject.ObjectId,
                        status.Param,
                        status.RemainingTime,
                        targetBattleChara,
                        target,
                        damageKind,
                        blocked,
                        parried,
                        sourceKind,
                        now,
                        ref blockMitigationCounted);
                }
            }
        }

        private void CollectStatus
        (
            uint                       statusID,
            uint                       sourceID,
            ushort                     param,
            float                      remainingTime,
            IBattleChara?              targetBattleChara,
            IGameObject                target,
            DamageKind                 damageKind,
            bool                       blocked,
            bool                       parried,
            MitigationStatusSourceKind sourceKind,
            DateTime                   now,
            ref bool                   blockMitigationCounted
        )
        {
            var sourceStatus = sourceKind == MitigationStatusSourceKind.CurrentSource;
            if (sourceStatus && !SourceDebuffStatusIDs.Contains(statusID) ||
                !seenStatusKeys.Add(((ulong)statusID << 32) | sourceID))
            {
                return;
            }

            var display = GetStatusInfo(statusID);
            var (stackCount, iconID) = ResolveStatusDisplay(display.IconID, display.MaxStacks, param & 0xFF);
            var displayRemainingTime = MathF.Max(0f, remainingTime);
            if (statusID == SACRED_SOIL_STATUS_ID && sacredSoilUntilUTC.TryGetValue(target.EntityID, out var seenUntil))
            {
                displayRemainingTime = MathF.Max(displayRemainingTime, (float)Math.Max(0d, (seenUntil - now).TotalSeconds));
            }

            if (MitigationByStatusID.TryGetValue(statusID, out var definition))
            {
                // 1100（受伤减轻）仅在深层迷宫内确定对应魔陶器/魔科学器：强化防御（40%）；深宫外保持普通中性效果展示。
                if (statusID == STATUS_DEEP_DUNGEON_STEEL && !IsInDeepDungeon())
                {
                    if (sourceKind == MitigationStatusSourceKind.Target)
                    {
                        mitigationBuilder.Add(new(
                            statusID, display.Name, iconID, displayRemainingTime, 0, stackCount,
                            MitigationStatusCategory.Vulnerability, true, false));
                    }

                    return;
                }

                var percentValue = ResolveStatusPercentValue(
                    statusID,
                    sourceID,
                    stackCount,
                    definition,
                    targetBattleChara,
                    target,
                    damageKind,
                    blocked,
                    parried,
                    ref blockMitigationCounted);
                mitigationBuilder.Add(new(
                    statusID,
                    display.Name,
                    iconID,
                    displayRemainingTime,
                    percentValue,
                    stackCount,
                    MitigationStatusCategory.Mitigation,
                    percentValue > 0,
                    percentValue > 0));
                return;
            }

            if (AlwaysShowStatusIDs.Contains(statusID))
            {
                mitigationBuilder.Add(new(
                    statusID, display.Name, iconID, displayRemainingTime, 0, stackCount,
                    MitigationStatusCategory.Shield, true, false));
                return;
            }

            if (sourceKind == MitigationStatusSourceKind.Target && TargetEffectStatusIDs.Contains(statusID))
            {
                mitigationBuilder.Add(new(
                    statusID, display.Name, iconID, displayRemainingTime, 0, stackCount,
                    MitigationStatusCategory.Vulnerability, true, false));
            }
        }

        private static int ResolveStatusPercentValue
        (
            uint                 statusID,
            uint                 sourceID,
            int                  stackCount,
            MitigationDefinition definition,
            IBattleChara?        targetBattleChara,
            IGameObject          target,
            DamageKind           damageKind,
            bool                 blocked,
            bool                 parried,
            ref bool             blockMitigationCounted
        )
        {
            var isSelfSource = sourceID == target.EntityID || sourceID == (uint)target.GameObjectID;
            var sourceHasInterventionBonus = statusID == 1174 &&
                HasAnyStatus(sourceID, targetBattleChara, isSelfSource, 1191, 74, 3829);
            var sourceLevel = statusID is 1934 or 1951 or 1826
                ? ResolveSourceLevel(sourceID, targetBattleChara, isSelfSource)
                : (byte)0;
            var sourceHasBlueTankMimicry = statusID is 2500 or 2119 &&
                HasStatus(sourceID, targetBattleChara, isSelfSource, STATUS_BLUE_TANK_MIMICRY);
            var isInEureka = statusID is 1647 or 1648 &&
                GameState.TerritoryIntendedUse == TerritoryIntendedUse.Eureka;
            var isInDeepDungeon = statusID == STATUS_DEEP_DUNGEON_STEEL && IsInDeepDungeon();
            var supportJobLevel = statusID switch
            {
                4231 => IsLocalPlayer(target) ? CrescentSupportJob.Knight.CurrentLevel : (byte)0,
                5318 => IsLocalPlayer(target) ? CrescentSupportJob.Dragoon.CurrentLevel : (byte)0,
                _ => (byte)0
            };

            return ResolvePercentValue(
                statusID,
                definition,
                damageKind,
                stackCount,
                blocked,
                parried,
                isSelfSource,
                sourceHasInterventionBonus,
                sourceLevel,
                sourceHasBlueTankMimicry,
                isInEureka,
                isInDeepDungeon,
                supportJobLevel,
                ref blockMitigationCounted);
        }

        internal static (int StackCount, uint IconID) ResolveStatusDisplay
        (
            uint baseIconID,
            byte maxStacks,
            int  rawStackCount
        )
        {
            if (maxStacks == 0)
            {
                return (1, baseIconID);
            }

            var stackCount = Math.Clamp(rawStackCount, 1, maxStacks);
            return (stackCount, baseIconID == 0 ? 0u : baseIconID + (uint)(stackCount - 1));
        }

        internal static int ResolvePercentValue
        (
            uint                 statusID,
            MitigationDefinition definition,
            DamageKind           damageKind,
            int                  stackCount,
            bool                 blocked,
            bool                 parried,
            bool                 isSelfSource,
            bool                 sourceHasInterventionBonus,
            byte                 sourceLevel,
            bool                 sourceHasBlueTankMimicry,
            bool                 isInEureka,
            bool                 isInDeepDungeon,
            byte                 supportJobLevel,
            ref bool             blockMitigationCounted
        )
        {
            switch (statusID)
            {
                case STATUS_DEEP_DUNGEON_STEEL:
                    return isInDeepDungeon ? 40 : 0;

                case 2675:
                    return isSelfSource ? 15 : 10;

                case 1174:
                    return sourceHasInterventionBonus ? 20 : 10;

                case 1934:
                case 1951:
                case 1826:
                    return sourceLevel is > 0 and < 98 ? 10 : 15;

                case 77:
                case 1175:
                case 4620:
                    if (!blocked || blockMitigationCounted)
                    {
                        return 0;
                    }

                    blockMitigationCounted = true;
                    return 20;

                case 4238:
                    return parried ? 15 : 0;

                case 2500:
                    return sourceHasBlueTankMimicry ? 40 : 20;

                case 2119:
                    return sourceHasBlueTankMimicry ? 15 : 5;

                case 2566:
                    return Math.Clamp(stackCount, 1, 4) * 5;

                case 1647:
                    return damageKind == DamageKind.Physical ? (isInEureka ? 99 : 50) : 0;

                case 1648:
                    return damageKind == DamageKind.Magical ? (isInEureka ? 99 : 50) : 0;

                case 4231:
                case 5318:
                    return supportJobLevel >= 4 ? 90 : 60;

                default:
                    return definition.PercentValueFor(damageKind);
            }
        }

        private static byte ResolveSourceLevel
        (
            uint          sourceID,
            IBattleChara? targetBattleChara,
            bool          isSelfSource
        )
        {
            var source = isSelfSource
                ? targetBattleChara as ICharacter
                : FindObject(sourceID) as ICharacter;
            return source?.Level ?? 0;
        }

        private static bool IsInDeepDungeon()
        {
            var framework = EventFramework.Instance();
            return framework != null && framework->GetInstanceContentDeepDungeon() != null;
        }

        private static bool IsLocalPlayer(IGameObject target)
        {
            var localPlayer = DalamudServices.ObjectTable.LocalPlayer;
            return localPlayer != null &&
                   (target.EntityID == localPlayer.EntityID || target.GameObjectID == localPlayer.GameObjectID);
        }

        private static bool HasStatus
        (
            uint          sourceID,
            IBattleChara? targetBattleChara,
            bool          isSelfSource,
            uint          requiredStatusID
        )
        {
            var source = isSelfSource ? targetBattleChara : FindObject(sourceID) as IBattleChara;
            if (source == null)
            {
                return false;
            }

            foreach (var status in source.ToBCStruct()->StatusManager.Status)
            {
                if (status.StatusId == requiredStatusID)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasAnyStatus
        (
            uint          sourceID,
            IBattleChara? targetBattleChara,
            bool          isSelfSource,
            uint          statusID1,
            uint          statusID2,
            uint          statusID3
        )
        {
            var source = isSelfSource ? targetBattleChara : FindObject(sourceID) as IBattleChara;
            if (source == null)
            {
                return false;
            }

            foreach (var status in source.ToBCStruct()->StatusManager.Status)
            {
                if (status.StatusId == statusID1 || status.StatusId == statusID2 || status.StatusId == statusID3)
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryGetDamageOverTimeStatus
        (
            IBattleChara?         target,
            IGameObject           source,
            out StatusDisplayInfo display
        )
        {
            display = default;
            if (target == null)
            {
                return false;
            }

            foreach (var status in target.ToBCStruct()->StatusManager.Status)
            {
                if (status.StatusId == 0 ||
                    status.SourceObject.ObjectId != source.EntityID &&
                    status.SourceObject.ObjectId != (uint)source.GameObjectID)
                {
                    continue;
                }

                if (CombatDataCatalog.Current.IsBleedStatus(status.StatusId))
                {
                    display = GetStatusInfo(status.StatusId);
                    return true;
                }
            }

            return false;
        }

        private StatusDisplayInfo GetStatusInfo(uint statusID)
        {
            if (statusCache.TryGetValue(statusID, out var cached))
            {
                return cached;
            }

            var info = LuminaGetter.TryGetRow<LuminaStatus>(statusID, out var row)
                ? new StatusDisplayInfo(row.Name.ToString(), row.Icon, row.MaxStacks)
                : new StatusDisplayInfo(statusID.ToString(CultureInfo.InvariantCulture), 0, 0);
            statusCache[statusID] = info;
            return info;
        }

        private static IGameObject? FindObject(uint id)
        {
            var objectTable = DalamudServices.ObjectTable;
            return CombatCharacterSnapshot.Find(id) ??
                   objectTable.SearchByID(id) ??
                   objectTable.SearchByEntityID(id);
        }

        #region 预置数据

        internal static readonly FrozenSet<uint> TargetEffectStatusIDs = new uint[]
        {
            21, 22, 29, 30, 37, 38, 55, 56, 59, 60, 63, 64,
            126, 200, 202, 331, 350, 406, 431, 444, 456, 483, 493, 494,
            520, 521, 522, 523, 524, 525, 563, 572, 573, 576, 578, 582,
            583, 586, 588, 600, 601, 621, 638, 640, 657, 658, 670, 685,
            691, 695, 714, 720, 721, 722, 804, 806, 812, 819, 820, 821,
            893, 894, 898, 899, 912, 929, 931, 934, 965, 1025, 1026, 1052,
            1053, 1054, 1089, 1137, 1138, 1157, 1208, 1226, 1255, 1260, 1272,
            1383, 1402, 1412, 1435, 1517, 1545, 1597, 1693, 1694, 1702, 1759, 1761,
            1763, 1776, 1782, 1789, 1845, 1973, 2090, 2091, 2094, 2095, 2096, 2097,
            2098, 2121, 2122, 2123, 2144, 2145, 2198, 2213, 2248, 2278, 2347,
            2371, 2465, 2506, 2508, 2521, 2801, 2902, 2903, 2912, 2937, 2940, 2941,
            2971, 2998, 3130, 3131, 3132, 3135, 3136, 3323, 3361, 3366, 3372,
            3401, 3414, 3415, 3516, 3536, 3557, 3619, 3757, 3935,
            3998, 4162, 4164, 4375, 4383, 4386, 4436, 4455, 4456, 4540, 4710, 4955,
            4957, 4958, 4959, 4960, 4961, 4963, 4964, 4997, 4998, 4999, 5000, 5001,
            5002, 5021, 5022, 5023, 5024, 5025, 5026, 5045, 5046, 5180, 5181, 5198,
            5199, 5336, 5337, 5338, 5392, 5393, 5431, 5432, 5467, 5551, 5552
        }.ToFrozenSet();

        #endregion

        #region 常量

        private const uint SACRED_SOIL_STATUS_ID = 299;

        private const uint STATUS_DEEP_DUNGEON_STEEL = 1100;

        private const uint STATUS_BLUE_TANK_MIMICRY = 2124;

        #endregion
    }

}
