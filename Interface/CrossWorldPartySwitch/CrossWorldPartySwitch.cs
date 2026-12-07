using System.Collections.Frozen;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Models;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class CrossWorldPartySwitch : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "CrossWorldPartySwitchTitle",
            ["Description"] = "CrossWorldPartySwitchDescription",
            ["Feature.CrossWorldPartySwitch.Button"] = "Feature.CrossWorldPartySwitch.Button",
            ["Feature.CrossWorldPartySwitch.ButtonTooltip"] = "Feature.CrossWorldPartySwitch.ButtonTooltip",
            ["Feature.CrossWorldPartySwitch.Error.Unavailable"] = "Feature.CrossWorldPartySwitch.Error.Unavailable",
            ["Feature.CrossWorldPartySwitch.Error.Timeout"] = "Feature.CrossWorldPartySwitch.Error.Timeout"
        });

    private static readonly CompSig SetRecruitmentInfoSig =
        new("48 8D 41 48 B9 07 00 00 00 ?? ?? ?? ?? ?? ?? ?? 48 8D 80 80 00 00 00 0F 10 02");
    private delegate nint SetRecruitmentInfoDelegate
    (
        InfoProxyCrossRealm* infoProxy,
        RecruitmentPayload*  payload
    );
    private SetRecruitmentInfoDelegate? SetRecruitmentInfo;

    private static readonly CompSig SendCreateRecruitmentSig =
        new("40 55 53 57 41 56 48 8D AC 24 ?? ?? ?? ?? 48 81 EC 88 0F 00 00");
    private delegate byte SendCreateRecruitmentDelegate
    (
        InfoProxyCrossRealm* infoProxy,
        int                  groupType
    );
    private SendCreateRecruitmentDelegate? SendCreateRecruitment;

    private static readonly CompSig EndRecruitmentSig =
        new("48 89 5C 24 10 48 89 74 24 18 57 48 81 EC 80 0F 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 8B F1 0F B6 DA");
    private delegate byte EndRecruitmentDelegate
    (
        InfoProxyCrossRealm* infoProxy,
        byte                 disbandParty
    );
    private EndRecruitmentDelegate? EndRecruitment;

    private TaskHelper? tasks;
    private bool        conversionActive;
    private bool        recruitmentStarted;
    private bool        recruitmentEnded;
    private bool        recruitmentFailed;
    private bool        endRequested;
    private int         expectedMemberCount;
    private long        crossWorldObservedAt;
    private long        recruitmentReadyAt;
    private long        nextAllowedAt;

    protected override void OnStart(FeatureLifetime activation)
    {
        ResolveNativeDelegates();

        tasks = new()
        {
            RetryIntervalMS = TASK_RETRY_INTERVAL_MS,
            TimeoutMS       = TASK_TIMEOUT_MS
        };
        tasks.LeaveBusyState += OnTasksLeaveBusy;
        activation.Add(tasks);
        activation.OnStopping(() => StopConversion());

        activation.OnStopping(() => DalamudServices.ClientState.Logout -= OnLogout);
        DalamudServices.ClientState.Logout += OnLogout;

        LogMessageManager.Instance().RegPost(OnPostLogMessage);
        activation.OnStopping(() => LogMessageManager.Instance().Unreg(OnPostLogMessage));

        InitializeNativeUI(activation);
    }

    protected override void OnStop()
    {
        StopConversion();
        tasks                 = null;
        SetRecruitmentInfo    = null;
        SendCreateRecruitment = null;
        EndRecruitment        = null;
        nextAllowedAt         = 0;
    }

    protected override bool OnInterruptAutomation()
    {
        if (!conversionActive && tasks?.IsBusy != true)
            return false;

        StopConversion();
        return true;
    }

    private void OnLogout
    (
        int type,
        int code
    ) => StopConversion(tryCleanupRecruitment: false);

    private void OnPostLogMessage
    (
        uint                logMessageID,
        LogMessageQueueItem _
    )
    {
        if (!conversionActive)
            return;

        if (StartSuccessMessages.Contains(logMessageID))
            recruitmentStarted = true;
        else if (EndSuccessMessages.Contains(logMessageID))
            recruitmentEnded = true;
        else if (FailureMessages.Contains(logMessageID))
            recruitmentFailed = true;
    }

    private void OnTasksLeaveBusy()
    {
        if (!conversionActive)
            return;

        FinishConversion(restoreCooldown: true);
    }

    private void StartConversion()
    {
        if (tasks is null || conversionActive || tasks.IsBusy)
            return;

        if (!CanConvertToCrossWorldParty())
        {
            NotifyHelper.Instance().ChatError(OmniLoc.Get(this, "Feature.CrossWorldPartySwitch.Error.Unavailable"));
            return;
        }

        conversionActive     = true;
        recruitmentStarted   = false;
        recruitmentEnded     = false;
        recruitmentFailed    = false;
        endRequested         = false;
        expectedMemberCount  = 0;
        crossWorldObservedAt = 0;
        recruitmentReadyAt   = 0;

        tasks.Enqueue(SendPrivateRecruitment, "SendPrivateRecruitment", TASK_TIMEOUT_MS, timeoutAction: OnConversionTimeout);
        tasks.Enqueue(WaitForCrossWorldRecruitmentReady, "WaitForCrossWorldRecruitmentReady", TASK_TIMEOUT_MS, timeoutAction: OnConversionTimeout);
        tasks.Enqueue(SendEndRecruitment, "SendEndRecruitment", TASK_TIMEOUT_MS, timeoutAction: OnConversionTimeout);
        tasks.Enqueue(WaitForRecruitmentEnded, "WaitForRecruitmentEnded", TASK_TIMEOUT_MS, timeoutAction: OnConversionTimeout);
    }

    private bool SendPrivateRecruitment()
    {
        if (!CanConvertToCrossWorldParty(ignoreBusy: true))
        {
            NotifyHelper.Instance().ChatError(OmniLoc.Get(this, "Feature.CrossWorldPartySwitch.Error.Unavailable"));
            FinishConversion(restoreCooldown: false);
            tasks?.Abort();
            return true;
        }

        var crossRealmProxy = GetCrossRealmProxy();
        var group = GroupManager.Instance()->GetGroup();
        if (crossRealmProxy == null || group == null ||
            SetRecruitmentInfo is null || SendCreateRecruitment is null)
        {
            NotifyHelper.Instance().ChatError(OmniLoc.Get(this, "Feature.CrossWorldPartySwitch.Error.Unavailable"));
            FinishConversion(restoreCooldown: false);
            tasks?.Abort();
            return true;
        }

        if (!TryBuildPrivateRecruitmentPayload(group, out var payload, out var memberCount))
        {
            NotifyHelper.Instance().ChatError(OmniLoc.Get(this, "Feature.CrossWorldPartySwitch.Error.Unavailable"));
            FinishConversion(restoreCooldown: false);
            tasks?.Abort();
            return true;
        }

        expectedMemberCount = memberCount;
        SetRecruitmentInfo(crossRealmProxy, &payload);
        if (SendCreateRecruitment(crossRealmProxy, NORMAL_RECRUITMENT_GROUP_TYPE) == 0)
        {
            NotifyHelper.Instance().ChatError(OmniLoc.Get(this, "Feature.CrossWorldPartySwitch.Error.Unavailable"));
            FinishConversion(restoreCooldown: false);
            tasks?.Abort();
            return true;
        }

        return true;
    }

    private bool WaitForCrossWorldRecruitmentReady()
    {
        if (!conversionActive)
            return true;

        if (recruitmentFailed || !DalamudServices.ClientState.IsLoggedIn ||
            DalamudServices.Condition[ConditionFlag.BetweenAreas] ||
            DalamudServices.Condition[ConditionFlag.BetweenAreas51])
        {
            FinishConversion(restoreCooldown: true);
            tasks?.Abort();
            return true;
        }

        if (!InfoProxyCrossRealm.IsCrossRealmParty() || !InfoProxyCrossRealm.IsLocalPlayerPartyLeader())
            return false;

        if (recruitmentEnded)
            return true;

        var now = Environment.TickCount64;
        if (crossWorldObservedAt == 0)
            crossWorldObservedAt = now;

        var recruiting = recruitmentStarted || DalamudServices.Condition[ConditionFlag.UsingPartyFinder];
        if (!recruiting)
            return false;

        // EndRecruitment(proxy, 0) 仅在跨服人数 > 1 时走保留队伍的撤招包，人数不足时必须继续等待避免误解散。
        var crossWorldMemberCount = InfoProxyCrossRealm.GetPartyMemberCount();
        if (crossWorldMemberCount <= 1)
            return false;

        if (crossWorldMemberCount < expectedMemberCount && now - crossWorldObservedAt < MEMBER_SYNC_GRACE_MS)
            return false;

        if (recruitmentReadyAt == 0)
            recruitmentReadyAt = now;

        return now - recruitmentReadyAt >= END_RECRUITMENT_SETTLE_MS;
    }

    private bool SendEndRecruitment()
    {
        if (!conversionActive)
            return true;

        if (recruitmentEnded || !DalamudServices.Condition[ConditionFlag.UsingPartyFinder])
            return true;

        var crossRealmProxy = GetCrossRealmProxy();
        if (crossRealmProxy == null || EndRecruitment is null)
        {
            FinishConversion(restoreCooldown: true);
            tasks?.Abort();
            return true;
        }

        if (!InfoProxyCrossRealm.IsCrossRealmParty() ||
            !InfoProxyCrossRealm.IsLocalPlayerPartyLeader() ||
            InfoProxyCrossRealm.GetPartyMemberCount() <= 1)
        {
            return false;
        }

        if (EndRecruitment(crossRealmProxy, 0) == 0)
            return false;

        endRequested = true;
        return true;
    }

    private bool WaitForRecruitmentEnded()
    {
        if (!conversionActive)
            return true;

        if (recruitmentEnded || !DalamudServices.Condition[ConditionFlag.UsingPartyFinder])
        {
            FinishConversion(restoreCooldown: true);
            return true;
        }

        if (recruitmentFailed && endRequested)
        {
            FinishConversion(restoreCooldown: true);
            tasks?.Abort();
            return true;
        }

        return false;
    }

    private void OnConversionTimeout()
    {
        TryEndLingeringRecruitment();
        NotifyHelper.Instance().ChatError(OmniLoc.Get(this, "Feature.CrossWorldPartySwitch.Error.Timeout"));
        FinishConversion(restoreCooldown: true);
    }

    private void StopConversion(bool tryCleanupRecruitment = true)
    {
        if (tryCleanupRecruitment && conversionActive)
            TryEndLingeringRecruitment();

        tasks?.Abort();
        FinishConversion(restoreCooldown: false);
    }

    private void FinishConversion(bool restoreCooldown)
    {
        var wasActive = conversionActive;
        conversionActive     = false;
        recruitmentStarted   = false;
        recruitmentEnded     = false;
        recruitmentFailed    = false;
        endRequested         = false;
        expectedMemberCount  = 0;
        crossWorldObservedAt = 0;
        recruitmentReadyAt   = 0;

        if (wasActive)
            RestoreCrossRealmRecruitmentBuffer();

        if (restoreCooldown)
            nextAllowedAt = Environment.TickCount64 + CONVERSION_COOLDOWN_MS;
    }

    private void TryEndLingeringRecruitment()
    {
        if (!DalamudServices.ClientState.IsLoggedIn ||
            EndRecruitment is null ||
            !DalamudServices.Condition[ConditionFlag.UsingPartyFinder] ||
            !InfoProxyCrossRealm.IsCrossRealmParty() ||
            !InfoProxyCrossRealm.IsLocalPlayerPartyLeader() ||
            InfoProxyCrossRealm.GetPartyMemberCount() <= 1)
        {
            return;
        }

        var crossRealmProxy = GetCrossRealmProxy();
        if (crossRealmProxy != null)
            EndRecruitment(crossRealmProxy, 0);
    }

    private void RestoreCrossRealmRecruitmentBuffer()
    {
        if (SetRecruitmentInfo is null)
            return;

        var crossRealmProxy = GetCrossRealmProxy();
        var agent = AgentLookingForGroup.Instance();
        if (crossRealmProxy == null || agent == null)
            return;

        if (agent->StoredRecruitmentInfo.NumberOfSlotsInMainParty == 0)
            return;

        var stored = agent->StoredRecruitmentInfo;
        SetRecruitmentInfo(crossRealmProxy, (RecruitmentPayload*)&stored);
    }

    private void ResolveNativeDelegates()
    {
        SetRecruitmentInfo    = SetRecruitmentInfoSig.ScanText() != nint.Zero
            ? SetRecruitmentInfoSig.GetDelegate<SetRecruitmentInfoDelegate>()
            : null;
        SendCreateRecruitment = SendCreateRecruitmentSig.ScanText() != nint.Zero
            ? SendCreateRecruitmentSig.GetDelegate<SendCreateRecruitmentDelegate>()
            : null;
        EndRecruitment        = EndRecruitmentSig.ScanText() != nint.Zero
            ? EndRecruitmentSig.GetDelegate<EndRecruitmentDelegate>()
            : null;
    }

    private bool HasNativeDelegates =>
        SetRecruitmentInfo is not null &&
        SendCreateRecruitment is not null &&
        EndRecruitment is not null;

    private bool CanConvertToCrossWorldParty(bool ignoreBusy = false)
    {
        if (!IsEnabled || Activation.IsStopping || !HasNativeDelegates)
            return false;

        if (!ignoreBusy && (conversionActive || tasks?.IsBusy == true || Environment.TickCount64 < nextAllowedAt))
            return false;

        if (!DalamudServices.ClientState.IsLoggedIn || !UIModule.IsScreenReady() || GameState.IsInPVPArea)
            return false;

        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] ||
            condition[ConditionFlag.BoundByDuty] ||
            condition[ConditionFlag.BoundByDuty56] ||
            condition[ConditionFlag.BoundByDuty95] ||
            condition[ConditionFlag.InDutyQueue] ||
            condition[ConditionFlag.WaitingForDuty] ||
            condition[ConditionFlag.WaitingForDutyFinder] ||
            condition[ConditionFlag.UsingPartyFinder] ||
            condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            return false;
        }

        var lfgAgent = AgentLookingForGroup.Instance();
        if (lfgAgent == null || !((AgentInterface*)lfgAgent)->IsActivatable())
            return false;

        if (InfoProxyCrossRealm.IsCrossRealmParty() || InfoProxyCrossRealm.IsAllianceRaid())
            return false;

        if (GetCrossRealmProxy() == null)
            return false;

        var groupManager = GroupManager.Instance();
        if (groupManager == null)
            return false;

        var group = groupManager->GetGroup();
        if (group == null || group->IsAlliance)
            return false;

        if (group->MemberCount is < MIN_LOCAL_PARTY_MEMBERS or > MAX_LOCAL_PARTY_MEMBERS)
            return false;

        var playerState = PlayerState.Instance();
        if (playerState == null || playerState->ContentId == 0 || playerState->EntityId == 0)
            return false;

        return group->IsEntityIdPartyLeader(playerState->EntityId);
    }

    private static bool TryBuildPrivateRecruitmentPayload
    (
        GroupManager.Group*    group,
        out RecruitmentPayload payload,
        out int                memberCount
    )
    {
        payload     = default;
        memberCount = 0;

        var playerState = PlayerState.Instance();
        var localContentID = playerState != null ? playerState->ContentId : 0;
        if (localContentID == 0)
            return false;

        var partyMemberProxy = GetPartyMemberProxy();
        var members = stackalloc ulong[STANDARD_PARTY_SLOTS];
        var jobs = stackalloc byte[STANDARD_PARTY_SLOTS];

        var agentHud = AgentHUD.Instance();
        var selfJob = agentHud != null ? (byte)agentHud->CharacterClassJobId : (byte)0;
        var count = 0;
        var foundSelf = false;
        var rawCount = Math.Min((int)group->MemberCount, STANDARD_PARTY_SLOTS);
        for (var index = 0; index < rawCount; index++)
        {
            var member = group->GetPartyMemberByIndex(index);
            if (member == null || member->ContentId == 0)
                continue;

            var job = ResolveMemberClassJob(member, partyMemberProxy, localContentID, selfJob);
            if (member->ContentId == localContentID)
            {
                if (foundSelf)
                    continue;

                foundSelf  = true;
                members[0] = member->ContentId;
                jobs[0]    = job;
                continue;
            }

            var targetSlot = count + 1;
            if (targetSlot >= STANDARD_PARTY_SLOTS)
                break;

            members[targetSlot] = member->ContentId;
            jobs[targetSlot]    = job;
            count++;
        }

        if (!foundSelf)
            return false;

        memberCount = count + 1;
        if (memberCount is < MIN_LOCAL_PARTY_MEMBERS or > MAX_LOCAL_PARTY_MEMBERS)
            return false;

        payload.ConditionFlags           = DEFAULT_CONDITION_FLAGS;
        payload.Password                 = (ushort)Random.Shared.Next(MIN_PRIVATE_PASSWORD, MAX_PRIVATE_PASSWORD_EXCLUSIVE);
        payload.LanguageFlags            = ALL_LANGUAGE_FLAGS;
        payload.NumberOfSlotsInMainParty = STANDARD_PARTY_SLOTS;
        payload.LimitRecruitingToWorld   = CROSS_WORLD_RECRUITMENT_FLAG;

        for (var slot = 0; slot < STANDARD_PARTY_SLOTS; slot++)
        {
            if (slot < memberCount)
            {
                payload.MemberContentIds[slot] = members[slot];
                payload.SlotFlags[slot]        = jobs[slot] == 0 ? FALLBACK_CLASS_JOB_ID : jobs[slot];
            }
            else
            {
                payload.MemberContentIds[slot] = 0;
                payload.SlotFlags[slot]        = OPEN_SLOT_ANY_JOB_FLAG;
            }
        }

        return true;
    }

    private static byte ResolveMemberClassJob
    (
        PartyMember*          member,
        InfoProxyPartyMember* partyMemberProxy,
        ulong                 localContentID,
        byte                  selfJob
    )
    {
        var job = member->ClassJob;
        if ((member->Level == 0 || job == 0) && partyMemberProxy != null)
        {
            var entry = partyMemberProxy->GetEntryByContentId(member->ContentId);
            if (entry != null && entry->Job != 0)
                job = entry->Job;
        }

        if (job == 0 && member->ContentId == localContentID)
            job = selfJob;

        return job == 0 ? FALLBACK_CLASS_JOB_ID : job;
    }

    private static InfoProxyCrossRealm* GetCrossRealmProxy()
    {
        var infoModule = InfoModule.Instance();
        return infoModule == null ? null : (InfoProxyCrossRealm*)infoModule->GetInfoProxyById(InfoProxyId.CrossRealmParty);
    }

    private static InfoProxyPartyMember* GetPartyMemberProxy()
    {
        var infoModule = InfoModule.Instance();
        return infoModule == null ? null : (InfoProxyPartyMember*)infoModule->GetInfoProxyById(InfoProxyId.PartyMember);
    }

    // 精确对应 InfoProxyCrossRealm::SetRecruitmentInfo 写入的 0x3F8 字节招募缓存布局。
    [StructLayout(LayoutKind.Explicit, Size = 0x3F8)]
    private struct RecruitmentPayload
    {
        [FieldOffset(0x18)] public ulong  ConditionFlags;
        [FieldOffset(0x22)] public ushort Password;
        [FieldOffset(0x24)] public byte   LanguageFlags;
        [FieldOffset(0x25)] public byte   NumberOfSlotsInMainParty;
        [FieldOffset(0x26)] public byte   LimitRecruitingToWorld;
        [FieldOffset(0x30)] public fixed ulong MemberContentIds[48];
        [FieldOffset(0x1B0)] public fixed ulong SlotFlags[48];
        [FieldOffset(0x330)] public fixed byte  Comment[192];
    }

    #region 常量

    private const int    NORMAL_RECRUITMENT_GROUP_TYPE  = 0;
    private const int    STANDARD_PARTY_SLOTS           = 8;
    private const int    MIN_LOCAL_PARTY_MEMBERS        = 2;
    private const int    MAX_LOCAL_PARTY_MEMBERS        = 7;
    private const int    MIN_PRIVATE_PASSWORD           = 1000;
    private const int    MAX_PRIVATE_PASSWORD_EXCLUSIVE = 10_000;
    private const int    TASK_RETRY_INTERVAL_MS         = 50;
    private const int    TASK_TIMEOUT_MS                = 8_000;
    private const int    MEMBER_SYNC_GRACE_MS           = 1_200;
    private const int    END_RECRUITMENT_SETTLE_MS      = 250;
    private const int    CONVERSION_COOLDOWN_MS         = 3_000;
    private const byte   ALL_LANGUAGE_FLAGS             = 0x0F;
    private const byte   CROSS_WORLD_RECRUITMENT_FLAG   = 1;
    private const byte   FALLBACK_CLASS_JOB_ID          = 46;
    private const ulong  DEFAULT_CONDITION_FLAGS        = 0x0001_0001;
    private const ulong  OPEN_SLOT_ANY_JOB_FLAG         = ulong.MaxValue;

    private static readonly FrozenSet<uint> StartSuccessMessages = [979, 980];
    private static readonly FrozenSet<uint> EndSuccessMessages   = [981, 982, 987, 988];
    private static readonly FrozenSet<uint> FailureMessages      = [957, 961, 964, 965, 967, 978, 7442, 7445, 7449, 7461, 7462, 7463, 7471, 7482, 7491, 7493];

    #endregion
}
