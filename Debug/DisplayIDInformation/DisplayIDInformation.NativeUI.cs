using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;
using OmenTools;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmenTools.OmenService.Contexts;
using OmenTools.OmenService.Core;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaItem = Lumina.Excel.Sheets.Item;
using LuminaStatus = Lumina.Excel.Sheets.Status;
using LuminaWeather = Lumina.Excel.Sheets.Weather;

namespace OmniToolbox.TreePublic;

public sealed partial class DisplayIDInformation
{
    private sealed unsafe class DisplayIDInformationNativeUI : IDisposable
    {
        private readonly DisplayIDInformationConfig     config;
        private readonly TooltipManager                 tooltipManager;
        private readonly AddonEventRegistry             addonEvents;
        private readonly FeatureLifetime                lifetime = new();
        private readonly Action<ItemTooltipContext>     itemTooltipHandler;
        private readonly Action<ActionTooltipContext>   actionTooltipHandler;
        private readonly Action<StatusTooltipContext>   statusTooltipHandler;
        private readonly Action<TextTooltipContext>     textTooltipHandler;
        private IDtrBarEntry?                           zoneInfoEntry;
        private uint                                    lastMapID;
        private uint                                    lastTerritoryID;
        private uint                                    lastWeatherID;
        private bool                                    lastShowZone;
        private bool                                    lastShowWeather;
        private nint                                    lastTargetAddress;
        private uint                                    lastTargetID;
        private bool                                    lastTargetShow;
        private string?                                 lastTargetText;
        private string?                                 lastTargetName;

        public DisplayIDInformationNativeUI(DisplayIDInformationConfig config)
        {
            this.config          = config;
            tooltipManager       = TooltipManager.Instance();
            addonEvents          = new(DalamudServices.AddonLifecycle);
            itemTooltipHandler   = OnItemTooltip;
            actionTooltipHandler = OnActionTooltip;
            statusTooltipHandler = OnStatusTooltip;
            textTooltipHandler   = OnTextTooltip;

            try
            {
                zoneInfoEntry = DalamudServices.DTRBar.Get("OmniToolbox-DisplayIdInformation-ZoneInfo");
                lifetime.Add(RemoveDtrEntry);

                tooltipManager.RegItem(itemTooltipHandler);
                lifetime.Add(() => tooltipManager.UnregItem(itemTooltipHandler));
                tooltipManager.RegAction(actionTooltipHandler);
                lifetime.Add(() => tooltipManager.UnregAction(actionTooltipHandler));
                tooltipManager.RegStatus(statusTooltipHandler);
                lifetime.Add(() => tooltipManager.UnregStatus(statusTooltipHandler));
                tooltipManager.RegText(textTooltipHandler);
                lifetime.Add(() => tooltipManager.UnregText(textTooltipHandler));

                lifetime.Add(RestoreTargetText);
                lifetime.Add(addonEvents.Dispose);
                addonEvents.Register(AddonEvent.PreDraw, "_TargetInfo", OnTargetAddon);
                addonEvents.Register(AddonEvent.PreDraw, "_TargetInfoMainTarget", OnTargetAddon);
                UpdateDtr();
            }
            catch
            {
                lifetime.Dispose();
                throw;
            }
        }

        public void UpdateDtr()
        {
            var mapID = GetCurrentMapID();
            var territoryID = DalamudServices.ClientState.TerritoryType;
            var weatherManager = WeatherManager.Instance();
            var weatherID = weatherManager == null ? 0u : weatherManager->WeatherId;
            if (mapID == lastMapID &&
                territoryID == lastTerritoryID &&
                weatherID == lastWeatherID &&
                config.DisplayZoneInfo == lastShowZone &&
                config.DisplayWeatherID == lastShowWeather)
            {
                return;
            }

            lastMapID       = mapID;
            lastTerritoryID = territoryID;
            lastWeatherID   = weatherID;
            lastShowZone    = config.DisplayZoneInfo;
            lastShowWeather = config.DisplayWeatherID;
            if (zoneInfoEntry is null)
            {
                return;
            }

            var text = DisplayIDInformationFormatter.FormatDtr(
                config.DisplayZoneInfo,
                config.DisplayWeatherID,
                mapID,
                territoryID,
                weatherID);
            zoneInfoEntry.Shown = text is not null;
            if (text is not null)
            {
                zoneInfoEntry.Text = text;
            }
        }

        public void Dispose() => lifetime.Dispose();

        private void OnItemTooltip(ItemTooltipContext context)
        {
            if (!config.DisplayItemID || context.ItemID == 0)
            {
                return;
            }

            var iconID = config.DisplayIconID && LuminaGetter.TryGetRow<LuminaItem>(context.ItemID, out var item)
                ? (uint)item.Icon
                : 0;
            using var builder = new RentedSeStringBuilder();
            builder.Builder
                .PushColorType(3)
                .Append(DisplayIDInformationFormatter.FormatIDSuffix(context.ItemID, iconID, config.DisplayIconID))
                .PopColorType();
            context.DisableEllipsis(TooltipItemField.UICategory);
            context.Field(TooltipItemField.UICategory).Append(builder.Builder.ToReadOnlySeString(), TooltipSeparator.None);
        }

        private void OnActionTooltip(ActionTooltipContext context)
        {
            if (!config.DisplayActionID || context.ActionID == 0)
            {
                return;
            }

            var iconID = config.DisplayIconID && LuminaGetter.TryGetRow<LuminaAction>(context.ActionID, out var action)
                ? (uint)action.Icon
                : 0;
            using var builder = new RentedSeStringBuilder();
            builder.Builder
                .PushColorType(3)
                .Append(DisplayIDInformationFormatter.FormatActionSuffix(
                    context.OriginalID,
                    context.ActionID,
                    config.DisplayActionIDResolved,
                    config.DisplayActionIDOriginal,
                    iconID,
                    config.DisplayIconID))
                .PopColorType();
            context.Field(TooltipActionField.Category).Append(builder.Builder.ToReadOnlySeString(), TooltipSeparator.None);
        }

        private void OnTargetAddon
        (
            AddonEvent _,
            AddonArgs  args
        )
        {
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null || !addon->IsVisible || addon->RootNode == null || !addon->RootNode->IsVisible())
            {
                return;
            }

            var targetPointer = TargetSystem.Instance()->Target;
            if (targetPointer == null ||
                DalamudServices.ObjectTable.CreateObjectReference((nint)targetPointer) is not { } target)
            {
                RestoreTargetText();
                return;
            }

            var baseID = target.ToStruct()->BaseId;
            if (baseID == 0)
            {
                RestoreTargetText();
                return;
            }

            var targetName = target.Name.ToString();
            var show = config.DisplayTargetID && DisplayIDInformationFormatter.ShouldDisplayTarget(target.ObjectKind, config);
            if (lastTargetAddress != target.Address ||
                lastTargetID != baseID ||
                lastTargetShow != show ||
                !string.Equals(lastTargetName, targetName, StringComparison.Ordinal) ||
                lastTargetText is null)
            {
                lastTargetAddress = target.Address;
                lastTargetID      = baseID;
                lastTargetShow    = show;
                lastTargetName    = targetName;
                lastTargetText    = show ? $"{targetName}  [{baseID}]" : targetName;
            }

            var stringArray = AtkStage.Instance()->GetStringArrayData(StringArrayType.Hud2);
            if (stringArray != null)
            {
                stringArray->SetValueAndUpdate(0, lastTargetText);
            }
        }

        private void OnTextTooltip(TextTooltipContext context)
        {
            if (!config.DisplayWeatherID)
            {
                return;
            }

            var weatherManager = WeatherManager.Instance();
            var weatherID = weatherManager == null ? 0u : weatherManager->WeatherId;
            if (weatherID == 0 || !LuminaGetter.TryGetRow<LuminaWeather>(weatherID, out var weather))
            {
                return;
            }

            if (TryAppendWeatherID(context.Text.Original.AsSpan(), weather.Name.ToString(), weatherID, out var modified))
            {
                context.Text.Set(new ReadOnlySeString(modified));
            }
        }

        private void OnStatusTooltip(StatusTooltipContext context)
        {
            if (!config.DisplayStatusID || context.StatusID is 0 or uint.MaxValue)
            {
                return;
            }

            var iconID = config.DisplayIconID && LuminaGetter.TryGetRow<LuminaStatus>(context.StatusID, out var status)
                ? status.Icon
                : 0;
            if (DisplayIDInformationFormatter.TryAppendTooltipID(
                    context.Text.Original.AsSpan(), context.StatusID, iconID, config.DisplayIconID, out var modified))
            {
                context.Text.Set(new ReadOnlySeString(modified));
            }
        }

        private void RestoreTargetText()
        {
            var targetPointer = TargetSystem.Instance()->Target;
            var targetName = targetPointer != null &&
                             DalamudServices.ObjectTable.CreateObjectReference((nint)targetPointer) is { } target
                ? target.Name.ToString()
                : string.Empty;

            var stringArray = AtkStage.Instance()->GetStringArrayData(StringArrayType.Hud2);
            if (stringArray != null)
            {
                stringArray->SetValueAndUpdate(0, targetName);
            }

            lastTargetAddress = nint.Zero;
            lastTargetID      = 0;
            lastTargetShow    = false;
            lastTargetText    = null;
            lastTargetName    = null;
        }

        private void RemoveDtrEntry()
        {
            zoneInfoEntry?.Remove();
            zoneInfoEntry = null;
        }

        private static uint GetCurrentMapID()
        {
            var mapID = AgentMap.Instance()->CurrentMapId;
            if (mapID == 0)
            {
                mapID = AgentMap.Instance()->SelectedMapId;
            }

            return mapID == 0 ? GameMain.Instance()->CurrentMapId : mapID;
        }

        private static bool TryAppendWeatherID
        (
            ReadOnlySeStringSpan text,
            string               weatherName,
            uint                 weatherID,
            out byte[]           modified
        )
        {
            modified = [];
            if (text.IsEmpty)
                return false;

            var plainText = text.ExtractText();
            var newlineIndex = plainText.IndexOf('\n');
            var firstLine = newlineIndex < 0 ? plainText : plainText[..newlineIndex];
            if (!string.Equals(firstLine.Trim(), weatherName, StringComparison.Ordinal))
            {
                return false;
            }

            return DisplayIDInformationFormatter.TryAppendTooltipID(text, weatherID, 0, false, out modified);
        }
    }

}
