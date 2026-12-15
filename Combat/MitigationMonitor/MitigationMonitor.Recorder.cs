using System.Globalization;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.DutyState;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using OmenTools;
using OmenTools.OmenService;
using OmniToolbox.Game;
using ClientObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using IBattleChara = OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds.IBattleChara;
using ICharacter = OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds.ICharacter;
using IGameObject = OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds.IGameObject;
using static OmniToolbox.TreePublic.MitigationMonitor;

namespace OmniToolbox.TreePublic;

public sealed partial class MitigationMonitor
{
    internal sealed unsafe class MitigationRecorder
    {
        private readonly MitigationCombatLog                 combatLog;
        private readonly MitigationSnapshotBuilder           snapshotBuilder       = new();
        private readonly object                              cacheSyncRoot         = new();
        private readonly HashSet<uint>                       friendlyEntityIds     = [];
        private Hook<ActionEffectHandler.Delegates.Receive>? ReceiveHook;
        private bool                                         pvpStateCleared;
        private long                                         nextEffectWarningTick;

        public MitigationRecorder(MitigationCombatLog combatLog) => this.combatLog = combatLog;

        public void Register(FeatureLifetime lifetime)
        {
            ReceiveHook = DalamudServices.Hook.HookFromAddress<ActionEffectHandler.Delegates.Receive>(
                ActionEffectHandler.MemberFunctionPointers.Receive,
                OnActionEffect);
            lifetime.Add(ReceiveHook.Dispose);
            lifetime.OnStopping(ReceiveHook.Disable);
            ReceiveHook.Enable();

            if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, 100))
            {
                throw new InvalidOperationException("Mitigation monitor update registration failed.");
            }

            lifetime.OnStopping(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));
            DalamudServices.DutyState.DutyWiped += OnDutyWiped;
            lifetime.OnStopping(() => DalamudServices.DutyState.DutyWiped -= OnDutyWiped);
            DalamudServices.DutyState.DutyCompleted += OnDutyCompleted;
            lifetime.OnStopping(() => DalamudServices.DutyState.DutyCompleted -= OnDutyCompleted);
            DalamudServices.ClientState.Logout += OnLogout;
            lifetime.OnStopping(() => DalamudServices.ClientState.Logout -= OnLogout);
            DalamudServices.ClientState.TerritoryChanged += OnTerritoryChanged;
            lifetime.OnStopping(() => DalamudServices.ClientState.TerritoryChanged -= OnTerritoryChanged);

            if (DalamudServices.ClientState.IsLoggedIn && !GameState.IsInPVPArea)
            {
                lock (cacheSyncRoot)
                {
                    var now = DateTime.UtcNow;
                    CombatCharacterSnapshot.Refresh();
                    RefreshRuntimeCacheNoLock(now, true);
                }
            }
        }

        public void Reset()
        {
            ReceiveHook     = null;
            pvpStateCleared = false;
            lock (cacheSyncRoot)
            {
                friendlyEntityIds.Clear();
                snapshotBuilder.ClearRuntime();
                CombatCharacterSnapshot.Clear();
            }
        }

        private void OnActionEffect
        (
            uint                               casterEntityID,
            GameCharacter*                     caster,
            Vector3*                           targetPosition,
            ActionEffectHandler.Header*        header,
            ActionEffectHandler.TargetEffects* effects,
            GameObjectId*                      targetEntityIds
        )
        {
            try
            {
                ProcessActionEffect(casterEntityID, caster, header, effects, targetEntityIds);
            }
            catch (Exception exception)
            {
                if (Environment.TickCount64 >= nextEffectWarningTick)
                {
                    nextEffectWarningTick = Environment.TickCount64 + 10_000;
                    DalamudServices.PluginLog.Warning(exception, "[MitigationMonitor] ActionEffect hook failed.");
                }
            }
            finally
            {
                ReceiveHook!.Original(casterEntityID, caster, targetPosition, header, effects, targetEntityIds);
            }
        }

        private void ProcessActionEffect
        (
            uint                               casterEntityID,
            GameCharacter*                     caster,
            ActionEffectHandler.Header*        header,
            ActionEffectHandler.TargetEffects* effects,
            GameObjectId*                      targetEntityIds
        )
        {
            if (!DalamudServices.ClientState.IsLoggedIn ||
                header == null ||
                effects == null ||
                targetEntityIds == null ||
                header->NumTargets == 0 ||
                ClearForPvp())
            {
                return;
            }

            if (combatLog.ShouldSuppressWrites() ||
                !DalamudServices.Condition[ConditionFlag.InCombat])
            {
                return;
            }

            var casterObject = caster == null ? null : &caster->GameObject;
            if (casterObject == null || casterObject->EntityId != casterEntityID)
            {
                var objectManager = GameObjectManager.Instance();
                casterObject = objectManager == null ? null : objectManager->Objects.GetObjectByEntityId(casterEntityID);
            }
            if (casterObject != null && casterObject->ObjectKind != ClientObjectKind.BattleNpc)
                return;

            CombatCharacterSnapshot.Refresh();
            if (FindObject(casterEntityID) is not IBattleChara source ||
                source.ObjectKind != ObjectKind.BattleNpc)
            {
                return;
            }

            lock (cacheSyncRoot)
            {
                var now = DateTime.UtcNow;
                if (friendlyEntityIds.Count == 0)
                {
                    RefreshRuntimeCacheNoLock(now, false);
                }

                var action = snapshotBuilder.GetActionInfo(header->ActionId);
                for (var index = 0; index < Math.Min((int)header->NumTargets, 32); index++)
                {
                    var targetID = targetEntityIds[index];
                    if (!friendlyEntityIds.Contains(targetID.ObjectId) ||
                        FindObject(targetID) is not { } target ||
                        !TryDecodeTargetDamage(&effects[index], out var damage))
                    {
                        continue;
                    }

                    var targetBattleChara = target as IBattleChara;
                    var targetCharacter = target as ICharacter;
                    snapshotBuilder.RefreshTarget(targetBattleChara, target, now);
                    if (header->ActionId is 188 or 23578)
                    {
                        snapshotBuilder.StartSacredSoil(target.EntityID, now);
                    }

                    var actionDisplay = snapshotBuilder.ResolveDamageAction(
                        header->ActionId,
                        action,
                        targetBattleChara,
                        source);
                    var statuses = snapshotBuilder.Build(
                        targetBattleChara,
                        source,
                        target,
                        damage.Kind,
                        damage.Blocked,
                        damage.Parried,
                        now);
                    combatLog.AddDamage(new(
                        MitigationRecordKind.Damage,
                        now,
                        default,
                        actionDisplay.Name,
                        source.Name,
                        target.EntityID,
                        target.Name,
                        CreateShortName(target.Name),
                        GetJobName(targetCharacter),
                        targetCharacter?.ClassJob.RowId ?? 0,
                        actionDisplay.SourceKind,
                        damage.Damage,
                        damage.Kind,
                        damage.Blocked,
                        damage.Parried,
                        damage.Missed,
                        damage.Invulnerable,
                        snapshotBuilder.CalculateMitigationPercent(statuses),
                        statuses,
                        GetShieldValue(targetCharacter),
                        targetCharacter?.CurrentHp ?? 0));
                }
            }
        }

        private void OnFrameworkUpdate(IFramework _)
        {
            if (!DalamudServices.ClientState.IsLoggedIn || ClearForPvp() || combatLog.ShouldSuppressWrites())
            {
                return;
            }

            lock (cacheSyncRoot)
            {
                var now = DateTime.UtcNow;
                CombatCharacterSnapshot.Refresh();
                RefreshRuntimeCacheNoLock(now, true);
            }
        }

        private bool ClearForPvp()
        {
            if (!GameState.IsInPVPArea)
            {
                pvpStateCleared = false;
                return false;
            }

            if (!pvpStateCleared)
            {
                combatLog.FinalizeAndClearRealtime(DateTime.UtcNow);
                pvpStateCleared = true;
                lock (cacheSyncRoot)
                {
                    friendlyEntityIds.Clear();
                    snapshotBuilder.ClearRuntime();
                }
            }

            return true;
        }

        private void RefreshRuntimeCacheNoLock
        (
            DateTime now,
            bool     detectDeaths
        )
        {
            friendlyEntityIds.Clear();
            TrackFriendlyNoLock(DalamudServices.ObjectTable.LocalPlayer, now, detectDeaths);
            foreach (var partyMember in DalamudServices.PartyList)
            {
                if (partyMember.EntityId == 0 || !friendlyEntityIds.Add(partyMember.EntityId))
                {
                    continue;
                }

                TrackFriendlyNoLock(
                    FindObject(partyMember.EntityId),
                    now,
                    detectDeaths);
            }

            snapshotBuilder.RefreshRuntime(now);
        }

        private void TrackFriendlyNoLock
        (
            IGameObject? target,
            DateTime     now,
            bool         detectDeaths
        )
        {
            if (target == null || target.EntityID == 0)
            {
                return;
            }

            friendlyEntityIds.Add(target.EntityID);
            snapshotBuilder.RefreshTarget(target as IBattleChara, target, now);
            if (!detectDeaths)
            {
                return;
            }

            var character = target as ICharacter;
            combatLog.UpdateFriendly(new(
                target.EntityID,
                !target.IsDead && (character == null || character.CurrentHp > 0),
                target.Name,
                CreateShortName(target.Name),
                GetJobName(character),
                character?.ClassJob.RowId ?? 0,
                GetShieldValue(character),
                character?.CurrentHp ?? 0), now);
        }

        private static bool TryDecodeTargetDamage
        (
            ActionEffectHandler.TargetEffects* targetEffects,
            out TargetDamageResult             result
        )
        {
            result = new()
            {
                Kind = DamageKind.Special
            };
            foreach (var effect in targetEffects->Effects)
            {
                switch ((ActionEffectType)effect.Type)
                {
                    case ActionEffectType.Miss:
                        result.Found = true;
                        result.Missed = true;
                        break;
                    case ActionEffectType.Invulnerable:
                        result.Found = true;
                        result.Invulnerable = true;
                        break;
                    case ActionEffectType.Damage:
                    case ActionEffectType.BlockedDamage:
                    case ActionEffectType.ParriedDamage:
                        result.Found = true;
                        result.Blocked |= (ActionEffectType)effect.Type == ActionEffectType.BlockedDamage;
                        result.Parried |= (ActionEffectType)effect.Type == ActionEffectType.ParriedDamage;
                        result.Kind = DecodeDamageKind(effect.Param1);
                        result.Damage += (effect.Param4 & 0x40) == 0
                            ? (uint)effect.Value
                            : (uint)effect.Value + ((uint)effect.Param3 << 16);
                        break;
                }
            }

            return result.Found;
        }

        private static DamageKind DecodeDamageKind(byte param1) => (param1 & 0x0F) switch
        {
            1 or 2 or 3 or 4 or 7 => DamageKind.Physical,
            5 => DamageKind.Magical,
            _ => DamageKind.Special
        };

        private static uint GetShieldValue(ICharacter? target) =>
            target == null || target.MaxHp == 0
                ? 0
                : (uint)Math.Max(0d, Math.Round(
                    target.MaxHp * target.ShieldPercentage / 100d,
                    MidpointRounding.AwayFromZero));

        private static string GetJobName(ICharacter? character) =>
            character?.ClassJob.ValueNullable?.Name.ToString() ?? string.Empty;

        private static IGameObject? FindObject(GameObjectId id)
        {
            var objectTable = DalamudServices.ObjectTable;
            return CombatCharacterSnapshot.Find(id.Id, id.ObjectId) ??
                   objectTable.SearchByID(id.Id) ??
                   objectTable.SearchByEntityID(id.ObjectId);
        }

        private static IGameObject? FindObject(uint entityID) =>
            CombatCharacterSnapshot.Find(entityID) ?? DalamudServices.ObjectTable.SearchByEntityID(entityID);

        private static string CreateShortName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "?";
            }

            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 2)
            {
                return $"{parts[0][0]}{parts[^1][0]}";
            }

            var text = new StringInfo(name.Trim());
            var length = Math.Min(2, text.LengthInTextElements);
            return length == 0 ? "?" : text.SubstringByTextElements(0, length);
        }

        private void OnDutyWiped(IDutyStateEventArgs _)
        {
            if (!DalamudServices.ClientState.IsLoggedIn || GameState.IsInPVPArea)
            {
                return;
            }

            combatLog.RecordWipe(DateTime.UtcNow);
            lock (cacheSyncRoot)
            {
                snapshotBuilder.ClearTargetWindows();
            }
        }

        private void OnDutyCompleted(IDutyStateEventArgs _)
        {
            if (!DalamudServices.ClientState.IsLoggedIn || GameState.IsInPVPArea)
            {
                return;
            }

            combatLog.RecordDutyCompleted(DateTime.UtcNow);
            lock (cacheSyncRoot)
            {
                snapshotBuilder.ClearTargetWindows();
            }
        }

        private void OnLogout
        (
            int _,
            int unusedReason
        ) => ClearRuntimeState();

        private void OnTerritoryChanged(uint _) => ClearRuntimeState();

        private void ClearRuntimeState()
        {
            combatLog.FinalizeAndClearRealtime(DateTime.UtcNow);
            pvpStateCleared = false;
            lock (cacheSyncRoot)
            {
                friendlyEntityIds.Clear();
                snapshotBuilder.ClearRuntime();
            }
        }
    }

}
