using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.InteropServices;
using Dalamud.Game;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Interop.Game.Models;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class LandLotteryCountdown
(
    LandLotteryCountdown.Settings config,
    Action                        saveConfig
) : OmniModuleBase
{
    public sealed class Settings
    {
        public Dictionary<string, long> CalibratedEntryAnchorsUnix { get; set; } = new(StringComparer.Ordinal);
    }

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Daily
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "LandLotteryCountdownTitle",
            ["Description"] = "LandLotteryCountdownDescription",
            ["Feature.LandLotteryCountdown.Remaining"] = "Feature.LandLotteryCountdown.Remaining"
        });

    private static readonly CompSig HandlePlacardSaleInfoSig = new(
        "48 89 5C 24 ?? 55 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 ?? 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 ?? 0F B6 BD");

    private static readonly CompSig SetHousingLotteryStatusSig = new(
        "48 89 5C 24 ?? 57 48 83 EC ?? 48 8B D9 48 8B FA 48 8B 49 ?? 48 85 C9 74 ?? BA ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 C7 43 ?? ?? ?? ?? ?? 33 D2");

    private delegate nint HandlePlacardSaleInfoDelegate
    (
        nint                agent,
        byte                housingType,
        ushort              territoryTypeID,
        byte                wardIndex,
        byte                plotIndex,
        short               apartmentNumber,
        PlacardSalePayload* saleInfo,
        nint                extra
    );

    private delegate nint SetHousingLotteryStatusDelegate
    (
        nint                         lotteryState,
        HousingLotteryStatusPayload* packet
    );

    private Hook<HandlePlacardSaleInfoDelegate>?   handlePlacardSaleInfoHook;
    private Hook<SetHousingLotteryStatusDelegate>? setHousingLotteryStatusHook;
    private LivePhaseObservation?                  observedPhaseEnd;
    private GlobalPhaseObservation?                observedGlobalPhase;

    protected override void OnStart(FeatureLifetime activation)
    {
        var hooks = new HookRegistry();
        var addons = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        activation.Add(hooks);
        activation.Add(addons);
        activation.OnStopping(() =>
        {
            addons.Dispose();
            hooks.Dispose();
        });

        if (HandlePlacardSaleInfoSig.ScanText() != 0)
        {
            handlePlacardSaleInfoHook = hooks.Register<HandlePlacardSaleInfoDelegate>(
                HandlePlacardSaleInfoSig,
                HandlePlacardSaleInfoDetour);
        }

        if (SetHousingLotteryStatusSig.ScanText() != 0)
        {
            setHousingLotteryStatusHook = hooks.Register<SetHousingLotteryStatusDelegate>(
                SetHousingLotteryStatusSig,
                SetHousingLotteryStatusDetour);
        }

        addons.Register(AddonEvent.PreRefresh, ADDON_NAME, OnContentsInfoPreRefresh);
    }

    protected override void OnStop()
    {
        handlePlacardSaleInfoHook   = null;
        setHousingLotteryStatusHook = null;
        observedPhaseEnd            = null;
        observedGlobalPhase         = null;
    }

    private nint HandlePlacardSaleInfoDetour
    (
        nint                agent,
        byte                housingType,
        ushort              territoryTypeID,
        byte                wardIndex,
        byte                plotIndex,
        short               apartmentNumber,
        PlacardSalePayload* saleInfo,
        nint                extra
    )
    {
        var hasPayload = saleInfo != null;
        var payload = hasPayload ? *saleInfo : default;
        var result = handlePlacardSaleInfoHook!.Original(
            agent,
            housingType,
            territoryTypeID,
            wardIndex,
            plotIndex,
            apartmentNumber,
            saleInfo,
            extra);

        if (hasPayload)
        {
            try
            {
                ObservePlacardSaleInfo(housingType, payload);
            }
            catch (Exception ex)
            {
                DalamudServices.PluginLog.Error(ex, "[LandLotteryCountdown] Failed to observe placard sale info.");
            }
        }

        return result;
    }

    private nint SetHousingLotteryStatusDetour
    (
        nint                         lotteryState,
        HousingLotteryStatusPayload* packet
    )
    {
        var hasPacket = packet != null;
        var payload = hasPacket ? *packet : default;
        var result = setHousingLotteryStatusHook!.Original(lotteryState, packet);

        if (hasPacket)
        {
            try
            {
                ObserveHousingLotteryStatus(payload);
            }
            catch (Exception ex)
            {
                DalamudServices.PluginLog.Error(ex, "[LandLotteryCountdown] Failed to observe housing lottery status.");
            }
        }

        return result;
    }

    private void OnContentsInfoPreRefresh
    (
        AddonEvent _,
        AddonArgs  args
    )
    {
        if (args is not AddonRefreshArgs refreshArgs ||
            refreshArgs.AtkValues == 0 ||
            refreshArgs.AtkValueCount == 0)
        {
            return;
        }

        var regionKey = ResolveCurrentRegionKey();
        if (regionKey is null)
        {
            return;
        }

        var values = (AtkValue*)refreshArgs.AtkValues;
        for (uint index = 0; index + 1 < refreshArgs.AtkValueCount; index++)
        {
            if (values[index].Type != AtkValueType.Int ||
                values[index].Int != HOUSING_LOTTERY_ROW)
            {
                continue;
            }

            ref var text = ref values[index + 1];
            if (text.Type is not (AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString) ||
                text.String.Value == null)
            {
                return;
            }

            var displayText = text.String.ToString();
            if (string.IsNullOrEmpty(displayText))
            {
                return;
            }

            if (!TryResolveRemainingSeconds(regionKey, GetCurrentUnixSeconds(), out var remainingSeconds))
            {
                return;
            }

            var totalHours = (int)(remainingSeconds / 3600);
            var minutes = (int)((remainingSeconds % 3600) / 60);
            var suffix = string.Format(
                CultureInfo.CurrentCulture,
                OmniLoc.Get(this, "Feature.LandLotteryCountdown.Remaining"),
                totalHours,
                minutes);
            text.SetManagedString($"{displayText}  {suffix}");
            return;
        }
    }

    private void ObservePlacardSaleInfo
    (
        byte               housingType,
        PlacardSalePayload payload
    )
    {
        if (housingType != HOUSING_TYPE_UNOWNED ||
            payload.PurchaseType != PURCHASE_TYPE_LOTTERY ||
            payload.LotteryState is not (PHASE_ENTRY or PHASE_RESULTS or PHASE_PREPARATION))
        {
            return;
        }

        var regionKey = ResolveCurrentRegionKey();
        if (regionKey is null)
        {
            return;
        }

        var nowUnix = GetCurrentUnixSeconds();
        var phaseEndsAtUnix = (long)payload.PhaseEndsAtUnix;
        if (phaseEndsAtUnix <= nowUnix ||
            phaseEndsAtUnix > MAX_VALID_UNIX_SECONDS ||
            phaseEndsAtUnix - nowUnix > MAX_OBSERVED_PHASE_REMAINING_SECONDS)
        {
            return;
        }

        if (payload.LotteryState is PHASE_ENTRY or PHASE_RESULTS)
        {
            observedPhaseEnd = new(regionKey, payload.LotteryState, phaseEndsAtUnix, nowUnix);
            observedGlobalPhase = new(regionKey, payload.LotteryState, nowUnix);
        }

        var calibratedAnchorUnix = DeriveEntryAnchorUnix(payload.LotteryState, phaseEndsAtUnix);
        if (calibratedAnchorUnix is < MIN_VALID_UNIX_SECONDS or > MAX_VALID_UNIX_SECONDS)
        {
            return;
        }

        if (payload.LotteryState == PHASE_PREPARATION &&
            observedPhaseEnd is { } live &&
            string.Equals(live.RegionKey, regionKey, StringComparison.Ordinal) &&
            !IsSameCyclePhase(DeriveEntryAnchorUnix(live.Phase, live.PhaseEndsAtUnix), calibratedAnchorUnix))
        {
            observedPhaseEnd = null;
        }

        UpdateCalibratedAnchor(regionKey, calibratedAnchorUnix);
    }

    private void ObserveHousingLotteryStatus(HousingLotteryStatusPayload payload)
    {
        if (payload.GlobalPhase is not (PHASE_ENTRY or PHASE_RESULTS))
        {
            return;
        }

        var regionKey = ResolveCurrentRegionKey();
        if (regionKey is null)
        {
            return;
        }

        observedGlobalPhase = new(regionKey, payload.GlobalPhase, GetCurrentUnixSeconds());
    }

    private void UpdateCalibratedAnchor
    (
        string regionKey,
        long   calibratedAnchorUnix
    )
    {
        config.CalibratedEntryAnchorsUnix ??= new(StringComparer.Ordinal);
        var anchors = config.CalibratedEntryAnchorsUnix;

        if (DefaultEntryAnchorsUnix.TryGetValue(regionKey, out var defaultAnchorUnix) &&
            IsSameCyclePhase(calibratedAnchorUnix, defaultAnchorUnix))
        {
            if (anchors.Remove(regionKey))
            {
                saveConfig();
            }

            return;
        }

        if (anchors.TryGetValue(regionKey, out var existingAnchorUnix) &&
            IsSameCyclePhase(existingAnchorUnix, calibratedAnchorUnix))
        {
            return;
        }

        anchors[regionKey] = calibratedAnchorUnix;
        saveConfig();
    }

    private bool TryResolveRemainingSeconds
    (
        string   regionKey,
        long     nowUnix,
        out long remainingSeconds
    )
    {
        if (observedPhaseEnd is { } live &&
            string.Equals(live.RegionKey, regionKey, StringComparison.Ordinal))
        {
            if (live.PhaseEndsAtUnix > nowUnix)
            {
                if (observedGlobalPhase is { } status &&
                    string.Equals(status.RegionKey, regionKey, StringComparison.Ordinal) &&
                    status.ObservedAtUnix > live.ObservedAtUnix &&
                    live.PhaseEndsAtUnix - status.ObservedAtUnix > PHASE_BOUNDARY_GRACE_SECONDS &&
                    status.Phase != live.Phase)
                {
                    observedPhaseEnd = null;
                }
                else
                {
                    remainingSeconds = live.PhaseEndsAtUnix - nowUnix;
                    return true;
                }
            }
            else
            {
                observedPhaseEnd = null;
            }
        }

        if (!TryGetEffectiveAnchorUnix(regionKey, out var anchorUnix))
        {
            remainingSeconds = 0;
            return false;
        }

        if (observedGlobalPhase is { } globalStatus &&
            string.Equals(globalStatus.RegionKey, regionKey, StringComparison.Ordinal) &&
            nowUnix >= globalStatus.ObservedAtUnix &&
            nowUnix - globalStatus.ObservedAtUnix <= CYCLE_SECONDS &&
            IsPhaseContradicted(anchorUnix, globalStatus))
        {
            remainingSeconds = 0;
            return false;
        }

        (_, _, remainingSeconds) = EvaluateSchedule(anchorUnix, nowUnix);
        return true;
    }

    private bool TryGetEffectiveAnchorUnix
    (
        string   regionKey,
        out long anchorUnix
    )
    {
        var calibrated = config.CalibratedEntryAnchorsUnix;
        if (calibrated is not null &&
            calibrated.TryGetValue(regionKey, out anchorUnix) &&
            anchorUnix is >= MIN_VALID_UNIX_SECONDS and <= MAX_VALID_UNIX_SECONDS)
        {
            return true;
        }

        return DefaultEntryAnchorsUnix.TryGetValue(regionKey, out anchorUnix);
    }

    private static string? ResolveCurrentRegionKey()
    {
        var playerState = DalamudServices.PlayerState;
        var regionRowID = playerState.CurrentWorld.ValueNullable?.DataCenter.ValueNullable?.Region.RowId ?? 0;
        if (regionRowID == 0)
        {
            regionRowID = playerState.HomeWorld.ValueNullable?.DataCenter.ValueNullable?.Region.RowId ?? 0;
        }

        if (regionRowID != 0)
        {
            return regionRowID switch
            {
                1 or 2 or 3 or 4 or 7 => REGION_GLOBAL,
                5 => REGION_CN,
                6 => REGION_KR,
                8 => REGION_TC,
                _ => $"region:{regionRowID}"
            };
        }

        return DalamudServices.ClientState.ClientLanguage switch
        {
            ClientLanguage.Japanese or ClientLanguage.English or
                ClientLanguage.German or ClientLanguage.French => REGION_GLOBAL,
            ClientLanguage.ChineseSimplified => REGION_CN,
            ClientLanguage.Korean => REGION_KR,
            ClientLanguage.ChineseTraditional or ClientLanguage.TraditionalChinese => REGION_TC,
            _ => null
        };
    }

    private static long GetCurrentUnixSeconds()
    {
        var serverUnix = GameState.ServerTimeUnix;
        return serverUnix is >= MIN_VALID_UNIX_SECONDS and <= MAX_VALID_UNIX_SECONDS
            ? serverUnix
            : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    private static long DeriveEntryAnchorUnix
    (
        byte lotteryState,
        long phaseEndsAtUnix
    ) => lotteryState switch
    {
        PHASE_ENTRY => phaseEndsAtUnix - ENTRY_PERIOD_SECONDS,
        PHASE_RESULTS => phaseEndsAtUnix - CYCLE_SECONDS,
        PHASE_PREPARATION => phaseEndsAtUnix,
        _ => 0
    };

    private static (byte Phase, long ElapsedInPhaseSeconds, long RemainingInPhaseSeconds) EvaluateSchedule
    (
        long anchorEntryStartUnix,
        long nowUnix
    )
    {
        var offset = (((nowUnix - anchorEntryStartUnix) % CYCLE_SECONDS) + CYCLE_SECONDS) % CYCLE_SECONDS;
        return offset < ENTRY_PERIOD_SECONDS
            ? (PHASE_ENTRY, offset, ENTRY_PERIOD_SECONDS - offset)
            : (PHASE_RESULTS, offset - ENTRY_PERIOD_SECONDS, CYCLE_SECONDS - offset);
    }

    private static bool IsSameCyclePhase
    (
        long leftUnix,
        long rightUnix
    )
    {
        var diff = (((leftUnix - rightUnix) % CYCLE_SECONDS) + CYCLE_SECONDS) % CYCLE_SECONDS;
        return Math.Min(diff, CYCLE_SECONDS - diff) <= PHASE_MATCH_TOLERANCE_SECONDS;
    }

    private static bool IsPhaseContradicted
    (
        long                   anchorEntryStartUnix,
        GlobalPhaseObservation status
    )
    {
        var (predictedPhase, elapsedInPhase, remainingInPhase) = EvaluateSchedule(anchorEntryStartUnix, status.ObservedAtUnix);
        return predictedPhase != status.Phase &&
               elapsedInPhase > PHASE_BOUNDARY_GRACE_SECONDS &&
               remainingInPhase > PHASE_BOUNDARY_GRACE_SECONDS;
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x28)]
    private struct PlacardSalePayload
    {
        [FieldOffset(0x00)] public byte PurchaseType;
        [FieldOffset(0x02)] public byte LotteryState;
        [FieldOffset(0x08)] public uint PhaseEndsAtUnix;
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x10)]
    private struct HousingLotteryStatusPayload
    {
        [FieldOffset(0x0D)] public byte GlobalPhase;
    }

    private readonly record struct LivePhaseObservation
    (
        string RegionKey,
        byte   Phase,
        long   PhaseEndsAtUnix,
        long   ObservedAtUnix
    );

    private readonly record struct GlobalPhaseObservation
    (
        string RegionKey,
        byte   Phase,
        long   ObservedAtUnix
    );

    #region 常量

    private const string ADDON_NAME = "ContentsInfo";

    private const int HOUSING_LOTTERY_ROW = 18;

    private const long SECONDS_PER_DAY = 24 * 60 * 60;

    private const long ENTRY_PERIOD_SECONDS = 5 * SECONDS_PER_DAY;

    private const long RESULTS_PERIOD_SECONDS = 4 * SECONDS_PER_DAY;

    private const long CYCLE_SECONDS = ENTRY_PERIOD_SECONDS + RESULTS_PERIOD_SECONDS;

    private const long MIN_VALID_UNIX_SECONDS = 1577836800;

    private const long MAX_VALID_UNIX_SECONDS = 4102444800;

    private const long MAX_OBSERVED_PHASE_REMAINING_SECONDS = 14 * SECONDS_PER_DAY;

    private const long PHASE_MATCH_TOLERANCE_SECONDS = 60;

    private const long PHASE_BOUNDARY_GRACE_SECONDS = 120;

    private const byte HOUSING_TYPE_UNOWNED = 1;

    private const byte PURCHASE_TYPE_LOTTERY = 2;

    private const byte PHASE_ENTRY = 1;

    private const byte PHASE_RESULTS = 2;

    private const byte PHASE_PREPARATION = 3;

    private const string REGION_GLOBAL = "global";

    private const string REGION_CN = "cn";

    private const string REGION_KR = "kr";

    private const string REGION_TC = "tc";

    // 四区均采用 9 日循环（申请 5 日 + 公示 4 日）且于 15:00:00 UTC 切期，仅起始相位不同；
    // 锚点表示某期申请期开始时刻（UTC 秒），查看任意抽选门牌时会自动校准覆盖。
    private static readonly FrozenDictionary<string, long> DefaultEntryAnchorsUnix =
        new Dictionary<string, long>(StringComparer.Ordinal)
        {
            // Global (JP/NA/EU/OCE): 2022-05-26 15:00:00Z，与 SimpleTweaksPlugin 及 PaissaDB 实测一致。
            [REGION_GLOBAL] = 1653577200,
            // CN: 2022-08-08 15:00:00Z（北京时间 23:00），与 house.ffxiv.cyou 四大区实测一致。
            [REGION_CN] = 1659970800,
            // KR: 2026-12-29 15:00:00Z（KST 12-30 00:00），来自韩服社区排期；查看门牌后自动校准。
            [REGION_KR] = 1798556400,
            // TC: 2026-03-09 15:00:00Z（台北时间 23:00），来自繁中服门牌实图与 2027 排期；查看门牌后自动校准。
            [REGION_TC] = 1773068400
        }.ToFrozenDictionary(StringComparer.Ordinal);

    #endregion
}
