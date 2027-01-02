using System.Globalization;
using System.Threading;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Common.Fishing;
using OmniToolbox.UI;
using OmniToolbox.UI.Controls;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class AutoFish
{
    private const string PANEL_WINDOW_ID = "###OmniAutoFishPanel";
    private const float  PANEL_WIDTH     = 304f;

    private static readonly uint[] TrackedBuffStatusIDs =
    [
        AutoFishSolver.STATUS_FISHERS_INTUITION,
        AutoFishSolver.STATUS_FISH_EYES,
        AutoFishSolver.STATUS_IDENTICAL_CAST,
        AutoFishSolver.STATUS_SURFACE_SLAP,
        AutoFishSolver.STATUS_CHUM,
        AutoFishSolver.STATUS_ANGLERS_FORTUNE,
        AutoFishSolver.STATUS_INEFFICIENT_HOOKING,
        AutoFishSolver.STATUS_PRIZE_CATCH,
        AutoFishSolver.STATUS_MAKESHIFT_BAIT,
        AutoFishSolver.STATUS_COLLECTORS_GLOVE,
        AutoFishSolver.STATUS_AMBITIOUS_LURE,
        AutoFishSolver.STATUS_MODEST_LURE
    ];

    private bool    panelCollapsed;
    private bool    panelRestore = true;
    private float   panelScale;
    private Vector2 panelViewport;

    public override bool DrawSettings()
    {
        var changed = false;

        var showPanelLabel = OmniLoc.Get(this, "Feature.AutoFish.ShowPanel");
        var assistLabel = OmniLoc.Get(this, "Feature.AutoFish.AutoAssistManual");
        var cordialsLabel = OmniLoc.Get(this, "Feature.AutoFish.UseCordials");
        var foodLabel = OmniLoc.Get(this, "Feature.AutoFish.AutoEatFood");
        var debugLogLabel = OmniLoc.Get(this, "Feature.AutoFish.DebugLogging");

        using (var table = OmniControls.SettingsTable(
                   "##autoFishSettingsTable",
                   [
                       OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(showPanelLabel), OmniControls.HelpIconSize()]),
                       OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(assistLabel), OmniControls.HelpIconSize()]),
                       OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(cordialsLabel), OmniControls.HelpIconSize()]),
                       OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(foodLabel), OmniControls.HelpIconSize()]),
                       OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(debugLogLabel), OmniControls.HelpIconSize()])
                   ],
                   ["##afShowPanel", "##afAssistManual", "##afUseCordials", "##afAutoEatFood"],
                   columnsPerRow: 4,
                   flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            if (table)
            {
                ImGui.TableNextColumn();
                var showPanel = config.ShowFishingPanel;
                if (OmniControls.CheckboxWithHelp(
                        $"{showPanelLabel}##autoFishShowPanel",
                        ref showPanel,
                        OmniLoc.Get(this, "Feature.AutoFish.ShowPanel.Help"),
                        showPanelLabel))
                {
                    config.ShowFishingPanel = showPanel;
                    changed                 = true;
                }

                ImGui.TableNextColumn();
                var assistManual = config.AutoAssistManualFishing;
                if (OmniControls.CheckboxWithHelp(
                        $"{assistLabel}##autoFishAssistManual",
                        ref assistManual,
                        OmniLoc.Get(this, "Feature.AutoFish.AutoAssistManual.Help"),
                        assistLabel))
                {
                    config.AutoAssistManualFishing = assistManual;
                    changed                        = true;
                }

                ImGui.TableNextColumn();
                var useCordials = config.UseCordials;
                if (OmniControls.CheckboxWithHelp(
                        $"{cordialsLabel}##autoFishUseCordials",
                        ref useCordials,
                        OmniLoc.Get(this, "Feature.AutoFish.UseCordials.Help"),
                        cordialsLabel))
                {
                    config.UseCordials = useCordials;
                    changed            = true;
                }

                ImGui.TableNextColumn();
                var autoEatFood = config.AutoEatFood;
                if (OmniControls.CheckboxWithHelp(
                        $"{foodLabel}##autoFishAutoEatFood",
                        ref autoEatFood,
                        OmniLoc.Get(this, "Feature.AutoFish.AutoEatFood.Help"),
                        foodLabel))
                {
                    config.AutoEatFood = autoEatFood;
                    changed            = true;
                }

                ImGui.TableNextColumn();
                var debugLogging = config.DebugLogging;
                if (OmniControls.CheckboxWithHelp(
                        $"{debugLogLabel}##autoFishDebugLogging",
                        ref debugLogging,
                        OmniLoc.Get(this, "Feature.AutoFish.DebugLogging.Help"),
                        debugLogLabel))
                {
                    config.DebugLogging = debugLogging;
                    changed             = true;
                }
            }
        }

        if (isRunning && !string.IsNullOrEmpty(statusText))
        {
            OmniControls.VerticalGap(OmniTheme.Scale(6f));
            ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.72f }, statusText);
        }

        if (changed)
            saveConfig();

        return changed;
    }

    private void DrawCompanionPanel()
    {
        if (!IsEnabled || !config.ShowFishingPanel || !DalamudServices.ClientState.IsLoggedIn)
            return;

        if (!IsInFishingStance(GetFishingHandler()))
            return;

        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
            return;

        using var font = Fonts.GetUIFont().Push();
        using var style = new OmniStyleScope();
        using var placement = new OmniWindowPlacement.WindowScope(PANEL_WINDOW_ID);

        var work = OmniWindowPlacement.GetWorkArea(PANEL_WINDOW_ID).Size;
        if (!panelScale.Equals(OmniTheme.ScaleValue) || panelViewport != work)
            panelRestore = true;
        panelScale    = OmniTheme.ScaleValue;
        panelViewport = work;

        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        var panelW = MathF.Max(OmniTheme.Scale(PANEL_WIDTH), MeasureMinimumCompanionWidth() + pad.X * 2f);

        if (panelRestore)
        {
            var initialPos = config.PanelPosition ?? ComputeDefaultPanelPosition(panelW);
            OmniWindowPlacement.SetNextWindowPosition(PANEL_WINDOW_ID, initialPos);
            panelRestore = false;
        }
        else
        {
            OmniWindowPlacement.SetNextWindowPosition(PANEL_WINDOW_ID, null);
        }

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground |
                    ImGuiWindowFlags.NoFocusOnAppearing;

        if (panelCollapsed)
        {
            ImGui.SetNextWindowSize(OmniTheme.CollapsedWindowSize(panelW), ImGuiCond.Always);
        }
        else
        {
            ImGui.SetNextWindowSize(new Vector2(panelW, 0f), ImGuiCond.Always);
            flags |= ImGuiWindowFlags.AlwaysAutoResize;
        }

        using var appearance = OmniWindowAppearance.BeginScope();
        if (!OmniWindowChrome.Begin(PANEL_WINDOW_ID, flags, panelCollapsed))
        {
            ImGui.End();
            return;
        }

        var suppressDrag = false;
        var collapseChanged = false;
        try
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                var pos = ImGui.GetWindowPos();
                if (config.PanelPosition is not { } saved || Vector2.DistanceSquared(pos, saved) > 0.25f)
                {
                    config.PanelPosition = pos;
                    saveConfig();
                }
            }

            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            var (framePos, frameSize) = OmniWindowChrome.GetFrameBounds(winPos, winSize, panelCollapsed);
            var chrome = OmniAutomationPanel.DrawChrome(
                framePos,
                frameSize,
                panelCollapsed,
                OmniLoc.Get(this, "Feature.AutoFish.PanelTitle"),
                "##collapseAutoFishPanel",
                "##closeAutoFishPanel");
            framePos += ImGui.GetWindowPos() - winPos;

            if (chrome.CloseClicked)
            {
                config.ShowFishingPanel = false;
                saveConfig();
                return;
            }

            collapseChanged = chrome.ApplyCollapse(ref panelCollapsed);
            if (panelCollapsed || collapseChanged)
                return;

            var headerH = OmniTheme.TitleBarHeight();
            var contentWidth = MathF.Max(1f, frameSize.X - pad.X * 2f);
            ImGui.SetCursorScreenPos(new Vector2(framePos.X + pad.X, framePos.Y + headerH + OmniTheme.Scale(6f)));
            ImGui.BeginGroup();
            ImGui.PushItemWidth(contentWidth);
            DrawCompanionPanelBody(player, contentWidth);
            ImGui.PopItemWidth();
            ImGui.EndGroup();
            ImGui.Dummy(new Vector2(0f, pad.Y));
            suppressDrag = ImGui.IsAnyItemHovered() || ImGui.IsAnyItemActive();
        }
        finally
        {
            if (!suppressDrag && !panelCollapsed && !collapseChanged)
                OmniWindowChrome.DragBackground();
            ImGui.End();
        }
    }

    private void DrawCompanionPanelBody(IPlayerCharacter player, float contentWidth)
    {
        var handler = GetFishingHandler();
        var state = handler != null ? handler->State : FishingState.None;
        var now = Environment.TickCount64;

        DrawCompanionHeaderCard(state, now, contentWidth);
        OmniControls.VerticalGap(OmniTheme.Scale(6f));
        DrawCompanionInfoRows(player, handler, contentWidth);
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        if (isRunning)
        {
            if (targetDeltaQuantity > 1)
            {
                DrawFishProgressRow(contentWidth, CollectedCount, targetDeltaQuantity);
                OmniControls.VerticalGap(OmniTheme.Scale(6f));
            }

            var stopLabel = OmniLoc.Get(this, "Feature.AutoFish.Panel.Stop");
            var btnH = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
            if (OmniControls.SmallButton($"{stopLabel}##panelAutoFishStop", true, new Vector2(contentWidth, btnH)))
                Stop(userInitiated: true);
        }
        else
        {
            var assistLabel = OmniLoc.Get(this, "Feature.AutoFish.AutoAssistManual");
            var assist = config.AutoAssistManualFishing;
            if (OmniControls.CheckboxWithHelp(
                    $"{assistLabel}##panelAutoFishAssist",
                    ref assist,
                    OmniLoc.Get(this, "Feature.AutoFish.AutoAssistManual.Help"),
                    assistLabel))
            {
                config.AutoAssistManualFishing = assist;
                saveConfig();
            }

            var hintText = assist
                ? OmniLoc.Get(this, "Feature.AutoFish.StatusManualAssist")
                : OmniLoc.Get(this, "Feature.AutoFish.Panel.AssistPaused");
            var hintColor = assist
                ? OmniTheme.Tokens.Success
                : OmniTheme.Tokens.Text with { W = 0.62f };
            using (ImRaii.PushColor(ImGuiCol.Text, hintColor))
                ImGui.TextUnformatted(hintText);
        }
    }

    private void DrawCompanionHeaderCard(FishingState state, long now, float contentWidth)
    {
        var lineH = ImGui.GetTextLineHeight();
        var lineGap = OmniTheme.Scale(3f);
        var textBlockH = lineH * 2f + lineGap;
        var iconSize = MathF.Round(MathF.Max(OmniTheme.Scale(42f), textBlockH));
        var padX = OmniTheme.Scale(8f);
        var padY = OmniTheme.Scale(7f);
        var gap = OmniTheme.Scale(9f);
        var cardH = MathF.Ceiling(MathF.Max(iconSize, textBlockH) + padY * 2f);
        var cardPos = ImGui.GetCursorScreenPos();
        var cardSize = new Vector2(MathF.Max(1f, contentWidth), cardH);
        var drawList = ImGui.GetWindowDrawList();

        OmniControls.DrawCardBackground(cardPos, cardSize, active: false, hoverProgress: 0f, framedBorder: true);

        var (displayItemID, titleText) = ResolveHeaderTitleAndIcon();
        var (subText, subColor) = ResolveHeaderActivity(state, now);

        var iconID = displayItemID != 0 && LuminaGetter.TryGetRow<Item>(displayItemID, out var itemRow)
            ? (uint)itemRow.Icon
            : 0u;

        var textX = cardPos.X + padX;
        var textWidth = MathF.Max(1f, cardSize.X - padX * 2f);
        if (iconID != 0)
        {
            var iconPos = new Vector2(cardPos.X + padX, MathF.Round(cardPos.Y + (cardH - iconSize) * 0.5f));
            FramedGameIcon.Draw(drawList, iconID, iconPos, new Vector2(iconSize), itemID: displayItemID);
            textX     = iconPos.X + iconSize + gap;
            textWidth = MathF.Max(1f, cardPos.X + cardSize.X - padX - textX);
        }

        var titleClipped = EllipsizePanelText(titleText, textWidth);
        var subClipped = EllipsizePanelText(subText, textWidth);
        var titleY = MathF.Round(cardPos.Y + (cardH - textBlockH) * 0.5f);
        var subY = MathF.Round(titleY + lineH + lineGap);

        drawList.AddText(new Vector2(textX, titleY), OmniTheme.Color(OmniTheme.Tokens.Text), titleClipped);
        drawList.AddText(new Vector2(textX, subY), OmniTheme.Color(subColor), subClipped);

        var titleTruncated = !string.Equals(titleClipped, titleText, StringComparison.Ordinal);
        var subTruncated = !string.Equals(subClipped, subText, StringComparison.Ordinal);

        ImGui.SetCursorScreenPos(cardPos);
        ImGui.Dummy(cardSize);
        if ((titleTruncated || subTruncated) && ImGui.IsItemHovered())
        {
            OmniControls.HelpTooltip(() =>
            {
                if (titleTruncated)
                    ImGui.TextUnformatted(titleText);
                if (subTruncated)
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, subColor))
                        ImGui.TextUnformatted(subText);
                }
            });
        }
    }

    private (uint DisplayItemID, string Title) ResolveHeaderTitleAndIcon()
    {
        if (isRunning && targetItemID != 0)
        {
            var iconItemID = activeGoalFishID != 0 ? activeGoalFishID : targetItemID;
            var title = targetDeltaQuantity > 1
                ? $"{targetItemName} ({CollectedCount}/{targetDeltaQuantity})"
                : targetItemName;
            return (iconItemID, title);
        }

        var ps = PlayerState.Instance();
        var baitID = ps != null ? ps->FishingBait : 0u;
        var displayItem = lastCaughtItemID != 0 ? lastCaughtItemID : baitID;

        if (!string.IsNullOrEmpty(manualSpotName))
            return (displayItem, manualSpotName);

        var zoneName = LuminaWrapper.GetZonePlaceName(DalamudServices.ClientState.TerritoryType);
        if (!string.IsNullOrEmpty(zoneName))
            return (displayItem, zoneName);

        return (displayItem, OmniLoc.Get(this, "Feature.AutoFish.Panel.ManualMode"));
    }

    private (string Text, Vector4 Color) ResolveHeaderActivity(FishingState state, long now)
    {
        if (isRunning && (isWaitingForWindow || awarenessStep != FishAwarenessResetStep.None))
        {
            return (string.IsNullOrEmpty(statusText) ? OmniLoc.Get(this, "Feature.AutoFish.Panel.State.PoleReady") : statusText, OmniTheme.Tokens.Warning);
        }

        var tugSuffix = FormatBiteTugBadge();
        var guaranteed = Volatile.Read(ref guaranteedBiteFlag) != 0;

        switch (state)
        {
            case FishingState.Bite:
            {
                var biteText = OmniLoc.Get(this, "Feature.AutoFish.Panel.State.Bite");
                if (!string.IsNullOrEmpty(tugSuffix))
                    biteText = $"{biteText} · {tugSuffix}";
                if (guaranteed)
                    biteText = $"{biteText} · {OmniLoc.Get(this, "Feature.AutoFish.Panel.GuaranteedBite")}";
                var color = currentBiteTug == FishTug.Legendary ? OmniTheme.Tokens.Error : OmniTheme.Tokens.Warning;
                return (biteText, color);
            }

            case FishingState.Hooking:
            {
                var hookText = OmniLoc.Get(this, "Feature.AutoFish.Panel.State.Hooking");
                if (!string.IsNullOrEmpty(tugSuffix))
                    hookText = $"{hookText} · {tugSuffix}";
                return (hookText, OmniTheme.ControlAccent);
            }

            case FishingState.ConfirmingCollectable:
                return (OmniLoc.Get(this, "Feature.AutoFish.Panel.State.Collectable"), OmniTheme.Tokens.Warning);

            case FishingState.LineInWater:
            {
                var elapsed = castStartedAt > 0 && now >= castStartedAt ? (now - castStartedAt) / 1000f : 0f;
                var timer = OmniNumberFormatter.FormatSeconds(elapsed, "0.0");
                var waitText = string.Format(
                    CultureInfo.InvariantCulture,
                    OmniLoc.Get(this, "Feature.AutoFish.Panel.State.WaitingBite"),
                    timer);
                if (guaranteed)
                    waitText = $"{waitText} · {OmniLoc.Get(this, "Feature.AutoFish.Panel.GuaranteedBite")}";
                return (waitText, guaranteed ? OmniTheme.Tokens.Success : OmniTheme.ControlAccent);
            }

            case FishingState.CastingOut:
                return (OmniLoc.Get(this, "Feature.AutoFish.Panel.State.Casting"), OmniTheme.ControlAccent);

            default:
            {
                if (isRunning && !string.IsNullOrEmpty(statusText))
                    return (statusText, OmniTheme.ControlAccent);
                return (OmniLoc.Get(this, "Feature.AutoFish.Panel.State.PoleReady"), OmniTheme.Tokens.Text with { W = 0.72f });
            }
        }
    }

    private string FormatBiteTugBadge() =>
        currentBiteTug switch
        {
            FishTug.Weak      => OmniLoc.Get(this, "Feature.AutoFish.Panel.Tug.Weak"),
            FishTug.Strong    => OmniLoc.Get(this, "Feature.AutoFish.Panel.Tug.Strong"),
            FishTug.Legendary => OmniLoc.Get(this, "Feature.AutoFish.Panel.Tug.Legendary"),
            _                 => string.Empty
        };

    private void DrawCompanionInfoRows(IPlayerCharacter player, FishingEventHandler* handler, float contentWidth)
    {
        var muted = OmniTheme.Tokens.Text with { W = 0.68f };

        // 行 1：当前鱼饵/游动饵 + GP
        var baitLabel = ResolveCurrentBaitLabel(handler);
        var gpText = $"GP {player.CurrentGp}/{player.MaxGp}";
        var gpW = ImGui.CalcTextSize(gpText).X;
        var gap = OmniTheme.Scale(8f);
        var leftW = MathF.Max(1f, contentWidth - gpW - gap);
        var startPos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var lineH = ImGui.GetTextLineHeight();

        drawList.AddText(startPos, OmniTheme.Color(muted), EllipsizePanelText(baitLabel, leftW));
        drawList.AddText(new Vector2(startPos.X + contentWidth - gpW, startPos.Y), OmniTheme.Color(OmniTheme.Tokens.Text), gpText);
        ImGui.Dummy(new Vector2(contentWidth, lineH));

        // 行 2：直感前置 / 最近钓获（仅存在时显示）
        if (isRunning && targetCatalogEntry is { RequiresPredators: true } && !HasStatus(player, AutoFishSolver.STATUS_FISHERS_INTUITION) && !string.IsNullOrEmpty(statusText))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Warning))
                ImGui.TextUnformatted(EllipsizePanelText(statusText, contentWidth));
        }
        else if (lastCaughtItemID != 0 && LuminaGetter.TryGetRow<Item>(lastCaughtItemID, out var lastFish))
        {
            var lastCatchText = $"{OmniLoc.Get(this, "Feature.AutoFish.Panel.LastCatch")}: {lastFish.Name}";
            using (ImRaii.PushColor(ImGuiCol.Text, muted))
                ImGui.TextUnformatted(EllipsizePanelText(lastCatchText, contentWidth));
        }

        // 行 3：活跃捕鱼状态标签（仅存在时显示）
        var buffLine = FormatActiveFishingBuffs(player);
        if (!string.IsNullOrEmpty(buffLine))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.ControlAccent))
                ImGui.TextUnformatted(EllipsizePanelText(buffLine, contentWidth));
        }
    }

    private string ResolveCurrentBaitLabel(FishingEventHandler* handler)
    {
        if (handler != null && handler->CurrentSelectedSwimBait >= 0)
        {
            var slot = handler->CurrentSelectedSwimBait;
            var swimbaits = handler->SwimBaitItemIds;
            if (slot < swimbaits.Length && swimbaits[slot] != 0 && LuminaGetter.TryGetRow<Item>(swimbaits[slot], out var swimItem))
                return $"{OmniLoc.Get(this, "Feature.AutoFish.Panel.Swimbait")}: {swimItem.Name}";
        }

        var ps = PlayerState.Instance();
        var baitID = ps != null ? ps->FishingBait : 0u;
        if (baitID == 0)
            baitID = activeBaitID;

        if (baitID != 0 && LuminaGetter.TryGetRow<Item>(baitID, out var baitRow))
        {
            var inv = InventoryManager.Instance();
            var count = inv != null ? inv->GetInventoryItemCount(baitID) : 0;
            return count > 0
                ? $"{OmniLoc.Get(this, "Feature.AutoFish.Panel.Bait")}: {baitRow.Name} ×{count}"
                : $"{OmniLoc.Get(this, "Feature.AutoFish.Panel.Bait")}: {baitRow.Name}";
        }

        return $"{OmniLoc.Get(this, "Feature.AutoFish.Panel.Bait")}: -";
    }

    private static string FormatActiveFishingBuffs(IPlayerCharacter player)
    {
        List<string>? names = null;
        byte anglersArt = 0;

        foreach (var status in player.StatusList)
        {
            if (status.StatusID == AutoFishSolver.STATUS_ANGLERS_ART)
            {
                anglersArt = (byte)Math.Clamp((int)status.Param, 0, 10);
                continue;
            }

            if (Array.IndexOf(TrackedBuffStatusIDs, status.StatusID) < 0)
                continue;

            if (LuminaGetter.TryGetRow<Lumina.Excel.Sheets.Status>(status.StatusID, out var stRow) && !stRow.Name.IsEmpty)
            {
                names ??= new List<string>(4);
                var name = stRow.Name.ToString();
                if (!names.Contains(name, StringComparer.Ordinal))
                    names.Add(name);
            }
        }

        if (anglersArt > 0 &&
            LuminaGetter.TryGetRow<Lumina.Excel.Sheets.Status>(AutoFishSolver.STATUS_ANGLERS_ART, out var artRow) &&
            !artRow.Name.IsEmpty)
        {
            names ??= new List<string>(2);
            names.Add($"{artRow.Name}×{anglersArt}");
        }

        return names is { Count: > 0 } ? string.Join(" · ", names) : string.Empty;
    }

    private static void DrawFishProgressRow(float width, int completed, int total)
    {
        var countText = $"{completed}/{total}";
        var countSize = ImGui.CalcTextSize(countText);
        var gap = OmniTheme.Scale(8f);
        var barW = MathF.Max(OmniTheme.Scale(40f), width - countSize.X - gap);
        var rowH = MathF.Max(countSize.Y, OmniTheme.Scale(8f));
        var barH = OmniTheme.Scale(6f);
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        var barPos = new Vector2(pos.X, MathF.Round(pos.Y + (rowH - barH) * 0.5f));
        var barMax = new Vector2(barPos.X + barW, barPos.Y + barH);
        var radius = barH * 0.5f;
        drawList.AddRectFilled(barPos, barMax, OmniTheme.Color(OmniTheme.Tokens.Border with { W = 0.55f }), radius);

        var fraction = total > 0 ? Math.Clamp((float)completed / total, 0f, 1f) : 0f;
        if (fraction > 0f)
        {
            var fillW = MathF.Max(barH, barW * fraction);
            drawList.AddRectFilled(barPos, new Vector2(barPos.X + fillW, barPos.Y + barH), OmniTheme.Color(OmniTheme.ControlAccent), radius);
        }

        var textPos = new Vector2(pos.X + barW + gap, MathF.Round(pos.Y + (rowH - countSize.Y) * 0.5f));
        drawList.AddText(textPos, OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.85f }), countText);
        ImGui.Dummy(new Vector2(width, rowH));
    }

    private float MeasureMinimumCompanionWidth()
    {
        var assistLabel = OmniLoc.Get(this, "Feature.AutoFish.AutoAssistManual");
        var assistW = OmniControls.MeasureCheckbox(assistLabel).X + OmniTheme.Scale(4f) + OmniControls.HelpIconSize().X;
        var titleW = OmniTextMeasurements.Measure(OmniLoc.Get(this, "Feature.AutoFish.PanelTitle")).X +
                     OmniTheme.TitleExpandIconRight() + OmniTheme.WindowInset() * 2f;
        return MathF.Max(assistW, titleW);
    }

    private static Vector2 ComputeDefaultPanelPosition(float panelW)
    {
        var work = OmniWindowPlacement.GetWorkArea(PANEL_WINDOW_ID);
        var x = work.Position.X + MathF.Max(OmniTheme.Scale(24f), work.Size.X - panelW - OmniTheme.Scale(48f));
        var y = work.Position.Y + OmniTheme.Scale(140f);
        return new Vector2(MathF.Round(x), MathF.Round(y));
    }

    private static string EllipsizePanelText(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 1f || ImGui.CalcTextSize(text).X <= maxWidth)
            return text;

        const string ELLIPSIS = "...";
        var ellipsisW = ImGui.CalcTextSize(ELLIPSIS).X;
        if (ellipsisW >= maxWidth)
            return ELLIPSIS;

        var lo = 0;
        var hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (ImGui.CalcTextSize(text[..mid]).X + ellipsisW <= maxWidth)
                lo = mid;
            else
                hi = mid - 1;
        }

        return lo <= 0 ? ELLIPSIS : string.Concat(text.AsSpan(0, lo), ELLIPSIS);
    }
}
