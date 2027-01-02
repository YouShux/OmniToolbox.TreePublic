using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;
using FFXIVClientStructs.FFXIV.Component.GUI;
using InteropGenerator.Runtime;
using AddonToolkit.Nodes;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.NativeUI;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class BetterUserMacro(BetterUserMacro.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "BetterUserMacroTitle",
            ["Description"] = "BetterUserMacroDescription",
            ["Feature.BetterUserMacro.CustomIcons"] = "Feature.BetterUserMacro.CustomIcons",
            ["Feature.BetterUserMacro.CustomIcons.Help"] = "Feature.BetterUserMacro.CustomIcons.Help",
            ["Feature.BetterUserMacro.DragSwap"] = "Feature.BetterUserMacro.DragSwap",
            ["Feature.BetterUserMacro.DragSwap.Help"] = "Feature.BetterUserMacro.DragSwap.Help",
            ["Feature.BetterUserMacro.EnableMacroQueueing"] = "Feature.BetterUserMacro.EnableMacroQueueing",
            ["Feature.BetterUserMacro.EnableMacroQueueing.Help"] = "Feature.BetterUserMacro.EnableMacroQueueing.Help",
            ["Feature.BetterUserMacro.LineNumbers"] = "Feature.BetterUserMacro.LineNumbers",
            ["Feature.BetterUserMacro.LineNumbers.Help"] = "Feature.BetterUserMacro.LineNumbers.Help",
            ["Feature.BetterUserMacro.Tooltips"] = "Feature.BetterUserMacro.Tooltips",
            ["Feature.BetterUserMacro.Tooltips.Help"] = "Feature.BetterUserMacro.Tooltips.Help"
        });

    private static readonly Vector2 MacroInputSizeOffset = new(20f, 150f);

    private readonly List<TextNode>                                lineNumberNodes  = new(MACRO_LINE_COUNT);
    private readonly MacroDropTarget?[]                            macroDropTargets = new MacroDropTarget?[(int)MACRO_SLOTS_PER_PAGE];
    private readonly Dictionary<string, uint>                      actionCache      = new(StringComparer.OrdinalIgnoreCase);
    private Hook<AddonActionBarBase.Delegates.ShowTooltip>?                      ShowTooltipHook;
    private Hook<AtkDragDropManager.Delegates.Drop>?                             MacroDropHook;
    private Hook<RaptureMacroModule.Delegates.SetSavePendingFlag>?               MacroSaveHook;
    private Hook<RaptureHotbarModule.Delegates.DeleteMacroSlots>?                DeleteMacroSlotsHook;
    private Hook<AtkModuleInterface.AtkEventInterface.Delegates.ReceiveEvent>?   MacroAgentReceiveEventHook;
    private delegate InputCallbackResult MacroInputCallbackDelegate
    (
        AtkUnitBase*      addon,
        InputCallbackType type,
        CStringPointer    rawString,
        CStringPointer    evaluatedString,
        int               eventKind
    );
    private Hook<MacroInputCallbackDelegate>? MacroInputCallbackHook;
    private bool                              macroIconsDirty = true;
    private AddonMacro*                       lineNumberAddon;
    private bool                              macroInputRepositioned;
    private nint                              macroDropAddonAddress;
    private uint                              focusMacroRefreshIndex = MACRO_SLOTS_PER_PAGE;
    private int                               suppressHotbarMacroDeleteDepth;
    private long                              macroScanRetryUntil;

    protected override void OnStart(FeatureLifetime activation)
    {
        var lifetime = Activation;
        lifetime.Add(() =>
        {
            ShowTooltipHook      = null;
            MacroDropHook        = null;
            MacroSaveHook        = null;
            DeleteMacroSlotsHook = null;
            MacroAgentReceiveEventHook?.Dispose();
            MacroAgentReceiveEventHook = null;
            MacroInputCallbackHook?.Dispose();
            MacroInputCallbackHook         = null;
            suppressHotbarMacroDeleteDepth = 0;
        });
        lifetime.OnStopping(() =>
        {
            MacroAgentReceiveEventHook?.Disable();
            MacroInputCallbackHook?.Disable();
        });
        ShowTooltipHook = DalamudServices.Hook.HookFromAddress<AddonActionBarBase.Delegates.ShowTooltip>(
            AddonActionBarBase.MemberFunctionPointers.ShowTooltip,
            OnShowTooltip);
        lifetime.Add(ShowTooltipHook.Dispose);
        lifetime.OnStopping(ShowTooltipHook.Disable);
        ShowTooltipHook.Enable();

        MacroDropHook = DalamudServices.Hook.HookFromAddress<AtkDragDropManager.Delegates.Drop>(
            AtkDragDropManager.MemberFunctionPointers.Drop,
            OnMacroDrop);
        lifetime.Add(MacroDropHook.Dispose);
        lifetime.OnStopping(MacroDropHook.Disable);
        MacroDropHook.Enable();
        MacroSaveHook = DalamudServices.Hook.HookFromAddress<RaptureMacroModule.Delegates.SetSavePendingFlag>(
            RaptureMacroModule.MemberFunctionPointers.SetSavePendingFlag, OnMacroSavePending);
        lifetime.Add(MacroSaveHook.Dispose);
        lifetime.OnStopping(MacroSaveHook.Disable);
        MacroSaveHook.Enable();
        DeleteMacroSlotsHook = DalamudServices.Hook.HookFromAddress<RaptureHotbarModule.Delegates.DeleteMacroSlots>(
            RaptureHotbarModule.MemberFunctionPointers.DeleteMacroSlots,
            OnDeleteMacroSlots);
        lifetime.Add(DeleteMacroSlotsHook.Dispose);
        lifetime.OnStopping(DeleteMacroSlotsHook.Disable);
        DeleteMacroSlotsHook.Enable();
        EnsureMacroAgentHook();
        macroIconsDirty     = true;
        macroScanRetryUntil = Environment.TickCount64 + 30_000;

        var condition = DalamudServices.Condition;
        lifetime.OnStopping(() => condition.ConditionChange -= OnConditionChanged);
        condition.ConditionChange += OnConditionChanged;
        var clientState = DalamudServices.ClientState;
        lifetime.OnStopping(() => clientState.Login -= OnLogin);
        clientState.Login += OnLogin;

        lifetime.Add(ClearMacroUI);
        var addonEvents = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        lifetime.OnStopping(addonEvents.Dispose);
        addonEvents.Register(AddonEvent.PostSetup, "Macro", OnMacroSetup);
        addonEvents.Register(AddonEvent.PostShow, "Macro", OnMacroRefresh);
        addonEvents.Register(AddonEvent.PreHide, "Macro", OnMacroFinalize);
        addonEvents.Register(AddonEvent.PreFinalize, "Macro", OnMacroFinalize);
        addonEvents.Register(AddonEvent.PreRefresh, "Macro", OnMacroPreRefresh);
        addonEvents.Register(AddonEvent.PostRefresh, "Macro", OnMacroRefresh);
        addonEvents.Register(AddonEvent.PostRequestedUpdate, "Macro", OnMacroRefresh);

        lifetime.OnStopping(() => UseActionManager.Instance().Unreg(OnPreUseAction));
        if (!UseActionManager.Instance().RegPreUseAction(OnPreUseAction))
        {
            throw new InvalidOperationException("Better user macro action queue registration failed.");
        }

        if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, 250))
        {
            throw new InvalidOperationException("Better user macro update registration failed.");
        }

        lifetime.OnStopping(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));
        if (AddonHelper.TryGetByName("Macro", out AddonMacro* addon) && IsMacroAddonVisible(addon))
            RefreshMacroUI(addon);
        OnFrameworkUpdate(DalamudServices.Framework);
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = Panel.Draw(config);
        macroIconsDirty |= changed;
        if (changed && AddonHelper.TryGetByName("Macro", out AddonMacro* addon) && IsMacroAddonVisible(addon))
            RefreshMacroUI(addon);
        return changed;
    }

    public bool TrySetSelectedMacroIcon(uint iconID)
    {
        if (!IsEnabled || Activation.IsStopping || !config.CustomIcons || iconID == 0)
        {
            return false;
        }

        var shellModule = RaptureShellModule.Instance();
        if (shellModule is not null && shellModule->MacroLocked)
        {
            return false;
        }

        if (!TryGetSelectedMacroContext(out var agent, out var addon, out var set, out var index))
            return false;

        var macroModule = RaptureMacroModule.Instance();
        var macro = macroModule is null ? null : macroModule->GetMacro(set, index);
        if (macroModule is null || macro is null)
        {
            return false;
        }

        if (macro->IconId == iconID)
            return true;

        ApplyMacroIcon(agent, addon, macroModule, macro, set, index, iconID);
        return true;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (Activation.IsStopping || !config.CustomIcons || !macroIconsDirty || DalamudServices.Condition.IsBetweenAreas)
        {
            return;
        }

        if (ScanAllMacroCustomIcons() || Environment.TickCount64 >= macroScanRetryUntil)
        {
            macroIconsDirty = false;
        }
    }

    private void OnPreUseAction
    (
        ref bool                        isPrevented,
        ref ActionType                  actionType,
        ref uint                        actionID,
        ref ulong                       targetID,
        ref uint                        extraParam,
        ref ActionManager.UseActionMode queueState,
        ref uint                        comboRouteID
    )
    {
        if (isPrevented ||
            Activation.IsStopping ||
            !config.EnableMacroQueueing ||
            actionType != ActionType.Action ||
            queueState != ActionManager.UseActionMode.Macro)
        {
            return;
        }

        queueState = ActionManager.UseActionMode.None;
    }

    private void OnShowTooltip
    (
        AddonActionBarBase* actionBar,
        AtkResNode*         macroResNode,
        NumberArrayData*    numberArray,
        StringArrayData*    stringArray,
        int                 numberArrayIndex,
        int                 stringArrayIndex
    )
    {
        if (config.Tooltips &&
            TryShowMacroActionTooltip(macroResNode, stringArray, stringArrayIndex, numberArrayIndex))
        {
            return;
        }

        ShowTooltipHook!.Original(
            actionBar,
            macroResNode,
            numberArray,
            stringArray,
            numberArrayIndex,
            stringArrayIndex);
    }

    private bool TryShowMacroActionTooltip
    (
        AtkResNode*      macroResNode,
        StringArrayData* stringArray,
        int              stringArrayIndex,
        int              numberArrayIndex
    )
    {
        if (macroResNode is null || stringArray is null || stringArrayIndex < 0 || stringArrayIndex >= stringArray->Size)
        {
            return false;
        }

        var realSlotID = (numberArrayIndex - 15) % 16;
        var realHotbarID = (numberArrayIndex - 15) / 272;
        if (realSlotID < 0 || realSlotID >= 16 || realHotbarID < 0)
        {
            return false;
        }

        var hotbarModule = RaptureHotbarModule.Instance();
        if (hotbarModule is null || realHotbarID >= hotbarModule->Hotbars.Length)
        {
            return false;
        }

        var hotbarSlot = hotbarModule->Hotbars[realHotbarID].Slots[realSlotID];
        if (hotbarSlot.CommandType != RaptureHotbarModule.HotbarSlotType.Macro)
        {
            return false;
        }

        var actionID = hotbarSlot.ApparentSlotType == RaptureHotbarModule.HotbarSlotType.Action
            ? hotbarSlot.ApparentActionId
            : ResolveMacroTooltipActionID(hotbarSlot.CommandId);
        if (actionID == 0)
        {
            return false;
        }

        AtkStage.Instance()->ShowActionTooltip(
            macroResNode,
            actionID,
            stringArray->StringArray[stringArrayIndex].ToString());
        return true;
    }

    private uint ResolveMacroTooltipActionID(uint commandID)
    {
        var set = commandID / 256u;
        var index = commandID % 256u;
        if (set >= MACRO_PAGE_COUNT || index >= MACRO_SLOTS_PER_PAGE)
        {
            return 0;
        }

        var macroModule = RaptureMacroModule.Instance();
        var macro = macroModule is null ? null : macroModule->GetMacro(set, index);
        if (macro is null || !macro->IsNotEmpty())
        {
            return 0;
        }

        for (var lineIndex = 0; lineIndex < MACRO_LINE_COUNT; lineIndex++)
        {
            var line = Parser.Decode(macro->Lines[lineIndex].AsSpan());
            if (!Parser.TryParseActionName(line, out var actionName) ||
            !TryResolveAction(actionName, out var actionID))
            {
                continue;
            }

            return actionID;
        }

        return 0;
    }

    private bool TryResolveAction
    (
        string   actionName,
        out uint actionID
    )
    {
        if (actionCache.TryGetValue(actionName, out var cached))
        {
            actionID = cached;
            return actionID > 0;
        }

        foreach (var action in LuminaGetter.Get<LuminaAction>())
        {
            if (!string.Equals(action.Name.ToString(), actionName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            actionCache[actionName] = action.RowId;
            actionID                = action.RowId;
            return actionID > 0;
        }

        actionCache[actionName] = default;
        actionID                = 0;
        return false;
    }

    private void OnMacroSetup
    (
        AddonEvent _,
        AddonArgs  args
    )
    {
        macroIconsDirty = true;
        var addon = (AddonMacro*)args.Addon.Address;
        if (addon is null)
        {
            return;
        }

        RefreshMacroUI(addon);
    }

    private void OnMacroRefresh
    (
        AddonEvent eventType,
        AddonArgs  args
    )
    {
        if (eventType == AddonEvent.PostShow)
            macroIconsDirty = true;

        var addon = (AddonMacro*)args.Addon.Address;
        if (addon is null)
        {
            return;
        }

        RefreshMacroUI(addon);
    }

    private void RefreshMacroUI(AddonMacro* addon)
    {
        if (Activation.IsStopping)
            return;

        EnsureMacroAgentHook();
        EnsureMacroLineNumbers(addon);
        EnsureMacroDropTargets(addon);
        var input = (AtkComponentTextInput*)addon->GetComponentByNodeId(119);
        if (MacroInputCallbackHook is null && input != null && input->Callback != null)
        {
            MacroInputCallbackHook = DalamudServices.Hook.HookFromAddress<MacroInputCallbackDelegate>(
                (nint)input->Callback, (callbackAddon, type, rawString, evaluatedString, eventKind) =>
                {
                    var result = MacroInputCallbackHook!.Original(callbackAddon, type, rawString, evaluatedString, eventKind);
                    if (config.CustomIcons && type == InputCallbackType.TextChanged &&
                        callbackAddon == AddonHelper.GetByName("Macro"))
                        ScanSelectedMacroEditorIcon();
                    return result;
                });
            MacroInputCallbackHook.Enable();
        }
        if (config.CustomIcons)
            ScanSelectedMacroEditorIcon();
    }

    private void OnMacroPreRefresh
    (
        AddonEvent _,
        AddonArgs  args
    )
    {
        ClearMacroDropTargets();
        if (focusMacroRefreshIndex < MACRO_SLOTS_PER_PAGE &&
            args is AddonRefreshArgs { AtkValueCount: >= 17, AtkValues: not 0 } refreshArgs)
        {
            var values = (AtkValue*)refreshArgs.AtkValues;
            if (values[0].Type is AtkValueType.Int or AtkValueType.UInt &&
                values[0].Int == 1 &&
                values[4].Type is AtkValueType.Int or AtkValueType.UInt &&
                (uint)values[4].Int == focusMacroRefreshIndex)
            {
                // values[0] = 4 会在 AddonMacro::OnRefresh (0x1412D93E0 -> 0x1412DA6D0) 内同步触发 FireCallback(8) 重入一次 values[0] = 1 刷新，必须单次消费避免递归栈溢出。
                focusMacroRefreshIndex = MACRO_SLOTS_PER_PAGE;
                values[0].Int          = 4;
            }
        }
    }

    private void OnMacroFinalize
    (
        AddonEvent _,
        AddonArgs  unusedArgs
    ) => ClearMacroUI();

    private static bool IsMacroAddonVisible(AddonMacro* addon) =>
        addon is not null &&
        addon->AtkUnitBase.IsVisible;

    private void EnsureMacroLineNumbers(AddonMacro* addon)
    {
        if (!config.LineNumbers || addon is null)
        {
            ClearMacroLineNumbers();
            return;
        }

        if (lineNumberAddon != addon)
        {
            ClearMacroLineNumbers();
        }

        if (lineNumberNodes.Count == MACRO_LINE_COUNT)
        {
            return;
        }

        var textInputNode = (AtkComponentNode*)addon->GetNodeById(119);
        if (textInputNode is null)
        {
            return;
        }

        RepositionMacroInputNode(textInputNode, MacroInputSizeOffset);
        lineNumberAddon        = addon;
        macroInputRepositioned = true;
        try
        {
            for (var index = 0; index < MACRO_LINE_COUNT; index++)
            {
                var lineNumberNode = new TextNode
                {
                    Position = new Vector2(460f, 119f + index * 14f),
                    Size = new Vector2(MacroInputSizeOffset.X - 5f, 14f),
                    FontType = FontType.Axis,
                    FontSize = 12,
                    AlignmentType = AlignmentType.TopRight,
                };
                using var builder = new RentedSeStringBuilder();
                lineNumberNode.Node->SetText(builder.Builder.Append(index + 1).GetViewAsSpan());
                lineNumberNode.AttachNode((AtkUnitBase*)addon);
                lineNumberNodes.Add(lineNumberNode);
            }
        }
        catch
        {
            ClearMacroLineNumbers();
            throw;
        }
    }

    private void ClearMacroLineNumbers()
    {
        if (lineNumberAddon is not null && macroInputRepositioned)
        {
            var textInputNode = (AtkComponentNode*)lineNumberAddon->GetNodeById(119);
            if (textInputNode is not null)
            {
                RepositionMacroInputNode(textInputNode, -MacroInputSizeOffset);
            }
        }

        for (var index = lineNumberNodes.Count - 1; index >= 0; index--)
        {
            NativeNodeDetach.DetachAndDispose(lineNumberNodes[index]);
        }

        lineNumberNodes.Clear();
        lineNumberAddon        = null;
        macroInputRepositioned = false;
    }

    private void EnsureMacroDropTargets(AddonMacro* addon)
    {
        if (!config.DragSwap || addon is null)
        {
            ClearMacroDropTargets();
            return;
        }

        var addonAddress = (nint)addon;
        if (macroDropAddonAddress != addonAddress)
        {
            ClearMacroDropTargets();
            macroDropAddonAddress = addonAddress;
        }

        for (var index = 0u; index < MACRO_SLOTS_PER_PAGE; index++)
        {
            var dragDrop = addon->DragDropComponent[(int)index].Value;
            if (dragDrop is null || dragDrop->OwnerNode is null)
            {
                continue;
            }

            if (macroDropTargets[(int)index] is { } target)
            {
                if (target.Component == dragDrop)
                {
                    dragDrop->AcceptedType = DragDropType.Macro;
                    continue;
                }

                RestoreMacroDropTarget(target);
            }

            macroDropTargets[(int)index] = new(dragDrop, dragDrop->AcceptedType);
            dragDrop->AcceptedType       = DragDropType.Macro;
        }
    }

    private void ClearMacroDropTargets()
    {
        for (var index = 0; index < macroDropTargets.Length; index++)
        {
            if (macroDropTargets[index] is not { } target)
            {
                continue;
            }

            RestoreMacroDropTarget(target);
            macroDropTargets[index] = null;
        }

        macroDropAddonAddress = 0;
    }

    private static void RestoreMacroDropTarget(MacroDropTarget target) => target.Component->AcceptedType = target.OriginalAcceptedType;

    private void OnMacroDrop
    (
        AtkDragDropManager*           manager,
        AtkEventData.AtkDragDropData* data,
        AtkComponentNode*             targetNode,
        DragDropType                  acceptedType,
        bool                          canNotAccept
    )
    {
        var sourceInterface = GetSourceDragDropInterface(manager, data);
        if (sourceInterface is not null && sourceInterface->DragDropType == DragDropType.Macro)
        {
            macroIconsDirty = true;
        }

        var addon = AddonHelper.GetByName<AddonMacro>("Macro");
        if (Activation.IsStopping ||
            !config.DragSwap ||
            !TryResolveMacroDropSlots(addon, sourceInterface, data, targetNode, out var sourceIndex, out var targetIndex) ||
            !TryMoveOrSwapMacro(manager, addon, sourceIndex, targetIndex))
        {
            MacroDropHook!.Original(manager, data, targetNode, acceptedType, canNotAccept);
        }
    }

    private static AtkDragDropInterface* GetSourceDragDropInterface
    (
        AtkDragDropManager*           manager,
        AtkEventData.AtkDragDropData* data
    )
    {
        // AtkDragDropManager (0x140643950 / 0x140643CF0): data->DragDropInterface 指向浮动预览组件 DragDropS，
        // 真实拖拽源接口保存在 manager->DragDrop1 (+0x98) 与 manager->DragDrop2 (+0xA0)。
        if (manager is not null)
        {
            if (manager->DragDrop1 is not null)
            {
                return manager->DragDrop1;
            }

            if (manager->DragDrop2 is not null)
            {
                return manager->DragDrop2;
            }
        }

        return data is null ? null : data->DragDropInterface;
    }

    private static bool TryResolveMacroDropSlots
    (
        AddonMacro*                   addon,
        AtkDragDropInterface*         sourceInterface,
        AtkEventData.AtkDragDropData* data,
        AtkComponentNode*             targetNode,
        out uint                      sourceIndex,
        out uint                      targetIndex
    )
    {
        sourceIndex = MACRO_SLOTS_PER_PAGE;
        targetIndex = MACRO_SLOTS_PER_PAGE;
        var hitNode = data is null ? null : (AtkResNode*)data->ComponentNode;
        if (!IsMacroAddonVisible(addon) ||
            sourceInterface is null ||
            sourceInterface->DragDropType != DragDropType.Macro ||
            (targetNode is null && hitNode is null))
        {
            return false;
        }

        for (var index = 0u; index < MACRO_SLOTS_PER_PAGE; index++)
        {
            var dragDrop = addon->DragDropComponent[(int)index].Value;
            if (dragDrop is null)
            {
                continue;
            }

            if (&dragDrop->AtkDragDropInterface == sourceInterface)
            {
                sourceIndex = index;
            }

            if ((targetNode is not null &&
                 (dragDrop->OwnerNode == targetNode || dragDrop->AtkDragDropInterface.ActiveNode == (AtkResNode*)targetNode)) ||
                (hitNode is not null &&
                 (dragDrop->OwnerNode == (AtkComponentNode*)hitNode || dragDrop->AtkDragDropInterface.ActiveNode == hitNode)))
            {
                targetIndex = index;
            }
        }

        if (sourceIndex >= MACRO_SLOTS_PER_PAGE && sourceInterface->ComponentNode is not null)
        {
            for (var index = 0u; index < MACRO_SLOTS_PER_PAGE; index++)
            {
                var dragDrop = addon->DragDropComponent[(int)index].Value;
                if (dragDrop is not null && dragDrop->OwnerNode == sourceInterface->ComponentNode)
                {
                    sourceIndex = index;
                    break;
                }
            }
        }

        return sourceIndex < MACRO_SLOTS_PER_PAGE &&
               targetIndex < MACRO_SLOTS_PER_PAGE &&
               sourceIndex != targetIndex;
    }

    private bool TryMoveOrSwapMacro
    (
        AtkDragDropManager* manager,
        AddonMacro*         addon,
        uint                sourceIndex,
        uint                targetIndex
    )
    {
        var shellModule = RaptureShellModule.Instance();
        if (shellModule is not null && shellModule->MacroLocked)
        {
            return false;
        }

        var agent = AgentMacro.Instance();
        var macroModule = RaptureMacroModule.Instance();
        if (agent is null || macroModule is null)
        {
            return false;
        }

        var set = agent->SelectedMacroSet;
        if (set >= MACRO_PAGE_COUNT)
        {
            return false;
        }

        var source = macroModule->GetMacro(set, sourceIndex);
        var target = macroModule->GetMacro(set, targetIndex);
        if (source is null || target is null || !source->IsNotEmpty())
        {
            return false;
        }

        var targetWasEmpty = !target->IsNotEmpty();
        if (!targetWasEmpty)
        {
            SwapMacro(source, target);
        }
        else
        {
            target->Copy(source);
            source->Clear();
        }

        var sourceCustomIcon = 0u;
        var targetCustomIcon = 0u;
        if (config.CustomIcons)
        {
            if (source->IsNotEmpty() && TryFindMacroCustomIcon(source, out sourceCustomIcon))
            {
                source->SetIcon(sourceCustomIcon);
            }

            if (TryFindMacroCustomIcon(target, out targetCustomIcon))
            {
                target->SetIcon(targetCustomIcon);
            }
        }

        macroModule->SetSavePendingFlag(true, set);
        if (targetWasEmpty)
        {
            MigrateMacroBindingsToEmptySlot(set, sourceIndex, targetIndex);
        }

        manager->CancelDragDrop(allowSoundEffect: false, suppressFlyBack: true);
        ReloadMacroSlots(set, sourceIndex, targetIndex);

        // 通过 AgentMacro 原生单槽位刷新同步起止槽位（含空槽锁定标记、底字序号、图标亮度与编辑器焦点）。
        agent->OpenMacro(set, sourceIndex);
        focusMacroRefreshIndex = targetIndex;
        try
        {
            agent->OpenMacro(set, targetIndex);
        }
        finally
        {
            focusMacroRefreshIndex = MACRO_SLOTS_PER_PAGE;
        }

        if (sourceCustomIcon > 0)
        {
            ApplyCustomAddonSlotIcon(addon, set, sourceIndex, sourceCustomIcon);
        }

        if (targetCustomIcon > 0)
        {
            ApplyCustomAddonSlotIcon(addon, set, targetIndex, targetCustomIcon);
        }

        return true;
    }

    private static void SwapMacro
    (
        RaptureMacroModule.Macro* first,
        RaptureMacroModule.Macro* second
    )
    {
        (first->IconId, second->IconId)                 = (second->IconId, first->IconId);
        (first->MacroIconRowId, second->MacroIconRowId) = (second->MacroIconRowId, first->MacroIconRowId);
        Utf8String.Swap(ref first->Name, ref second->Name);
        for (var index = 0; index < MACRO_LINE_COUNT; index++)
        {
            Utf8String.Swap(ref first->Lines[index], ref second->Lines[index]);
        }
    }

    private void ScanSelectedMacroEditorIcon()
    {
        if (!TryGetSelectedMacroContext(out var agent, out var addon, out var set, out var index))
        {
            return;
        }

        var macroModule = RaptureMacroModule.Instance();
        var macro = macroModule is null ? null : macroModule->GetMacro(set, index);
        if (macroModule is null || macro is null ||
            !Parser.TryFindCustomIcon(agent->RawMacroString.AsSpan(), out var iconID))
        {
            return;
        }

        if (macro->IconId != iconID)
        {
            ApplyMacroIcon(agent, addon, macroModule, macro, set, index, iconID);
            return;
        }

        ApplyCustomAddonSlotIcon(addon, set, index, iconID);
    }

    private void OnConditionChanged
    (
        ConditionFlag flag,
        bool          value
    )
    {
        if (value || flag is not (ConditionFlag.BetweenAreas or ConditionFlag.BetweenAreas51))
        {
            return;
        }

        OnLogin();
    }

    private void OnLogin()
    {
        EnsureMacroAgentHook();
        macroIconsDirty     = true;
        macroScanRetryUntil = Environment.TickCount64 + 30_000;
    }

    private void EnsureMacroAgentHook()
    {
        if (MacroAgentReceiveEventHook is not null || Activation.IsStopping)
        {
            return;
        }

        var agent = (AgentInterface*)AgentMacro.Instance();
        if (agent is null || agent->VirtualTable is null || agent->VirtualTable->ReceiveEvent is null)
        {
            return;
        }

        MacroAgentReceiveEventHook = DalamudServices.Hook.HookFromAddress<AtkModuleInterface.AtkEventInterface.Delegates.ReceiveEvent>(
            (nint)agent->VirtualTable->ReceiveEvent,
            OnMacroAgentReceiveEvent);
        MacroAgentReceiveEventHook.Enable();
    }

    private void OnDeleteMacroSlots
    (
        RaptureHotbarModule* hotbarModule,
        byte                 macroSet,
        byte                 macroIndex
    )
    {
        if (suppressHotbarMacroDeleteDepth > 0)
        {
            return;
        }

        DeleteMacroSlotsHook!.Original(hotbarModule, macroSet, macroIndex);
    }

    private AtkValue* OnMacroAgentReceiveEvent
    (
        AtkModuleInterface.AtkEventInterface* thisPtr,
        AtkValue*                             returnValue,
        AtkValue*                             values,
        uint                                  valueCount,
        ulong                                 eventKind
    )
    {
        var agent = AgentMacro.Instance();
        if (Activation.IsStopping ||
            !config.DragSwap ||
            agent is null ||
            thisPtr != (AtkModuleInterface.AtkEventInterface*)agent ||
            !TryResolveMacroContextEvent(agent, eventKind, out var set, out var index, out var preserveBindings))
        {
            return MacroAgentReceiveEventHook!.Original(thisPtr, returnValue, values, valueCount, eventKind);
        }

        var commandID = EncodeMacroCommandID(set, index);
        Span<bool> quickPanelMask = stackalloc bool[QUICK_PANEL_COUNT * QUICK_PANEL_SLOTS];
        var hasQuickPanelMatches = preserveBindings && CaptureQuickPanelMacroMask(commandID, quickPanelMask);
        if (preserveBindings)
        {
            suppressHotbarMacroDeleteDepth++;
        }

        AtkValue* result;
        try
        {
            result = MacroAgentReceiveEventHook!.Original(thisPtr, returnValue, values, valueCount, eventKind);
        }
        finally
        {
            if (preserveBindings)
            {
                suppressHotbarMacroDeleteDepth--;
            }
        }

        if (hasQuickPanelMatches)
        {
            RestoreQuickPanelMacroMask(commandID, quickPanelMask);
        }

        if (config.CustomIcons)
        {
            var macroModule = RaptureMacroModule.Instance();
            var macro = macroModule is null ? null : macroModule->GetMacro(set, index);
            if (macroModule is not null &&
                macro is not null &&
                macro->IsNotEmpty() &&
                TryFindMacroCustomIcon(macro, out var customIcon))
            {
                if (macro->IconId != customIcon)
                {
                    macro->SetIcon(customIcon);
                    macroModule->SetSavePendingFlag(true, set);
                }

                if (AddonHelper.TryGetByName("Macro", out AddonMacro* addon))
                {
                    ApplyCustomAddonSlotIcon(addon, set, index, customIcon);
                }
            }
        }

        ReloadMacroSlots(set, index, MACRO_SLOTS_PER_PAGE);
        return result;
    }

    private static bool TryResolveMacroContextEvent
    (
        AgentMacro* agent,
        ulong       eventKind,
        out uint    set,
        out uint    index,
        out bool    preserveBindings
    )
    {
        set              = MACRO_PAGE_COUNT;
        index            = MACRO_SLOTS_PER_PAGE;
        preserveBindings = false;

        switch (eventKind)
        {
            case MACRO_EVENT_PASTE:
            case MACRO_EVENT_CUT:
                set              = agent->SelectedMacroSet;
                index            = agent->SelectedMacroIndex;
                preserveBindings = true;
                return set < MACRO_PAGE_COUNT && index < MACRO_SLOTS_PER_PAGE;

            case MACRO_EVENT_UNDO:
            case MACRO_EVENT_REDO:
                var historyIndex = eventKind == MACRO_EVENT_UNDO
                    ? agent->CurrentHistoryIndex > 1 ? agent->CurrentHistoryIndex - 1 : 0
                    : (uint)agent->CurrentHistoryIndex < MACRO_HISTORY_CAPACITY ? agent->CurrentHistoryIndex : 0;
                ref var entry = ref agent->ChangeHistory[historyIndex];
                if (!entry.IsValid ||
                    entry.EventKind is not ((uint)MACRO_EVENT_PASTE or (uint)MACRO_EVENT_CUT or (uint)MACRO_EVENT_DELETE))
                {
                    return false;
                }

                set              = entry.Set;
                index            = entry.Index;
                preserveBindings = entry.EventKind != (uint)MACRO_EVENT_DELETE;
                return set < MACRO_PAGE_COUNT && index < MACRO_SLOTS_PER_PAGE;

            default:
                return false;
        }
    }

    private void OnMacroSavePending
    (
        RaptureMacroModule* module,
        bool                needsSave,
        uint                set
    )
    {
        MacroSaveHook!.Original(module, needsSave, set);
        if (needsSave)
            macroIconsDirty = true;
    }

    private bool ScanAllMacroCustomIcons()
    {
        var macroModule = RaptureMacroModule.Instance();
        var contentID = DalamudServices.PlayerState.ContentId;
        if (!DalamudServices.ClientState.IsLoggedIn || macroModule is null || contentID == 0 ||
            macroModule->CharacterContentId != contentID)
            return false;

        var addon = AddonHelper.GetByName<AddonMacro>("Macro");
        var currentSet = GetCurrentMacroSet();
        if (!IsMacroAddonVisible(addon) || currentSet >= MACRO_PAGE_COUNT)
        {
            addon = null;
        }

        var changed = false;
        var anyMacro = false;
        for (var set = 0u; set < MACRO_PAGE_COUNT; set++)
        {
            var changedPage = false;
            for (var index = 0u; index < MACRO_SLOTS_PER_PAGE; index++)
            {
                var macro = macroModule->GetMacro(set, index);
                if (macro is null || !macro->IsNotEmpty())
                {
                    continue;
                }

                anyMacro = true;
                if (!TryFindMacroCustomIcon(macro, out var iconID))
                {
                    continue;
                }

                if (macro->IconId != iconID)
                {
                    macro->SetIcon(iconID);
                    changedPage = true;
                    changed     = true;
                }

                if (addon is not null && currentSet == set)
                {
                    ApplyCustomAddonSlotIcon(addon, set, index, iconID);
                }
            }

            if (changedPage)
            {
                macroModule->SetSavePendingFlag(true, set);
            }
        }

        if (!anyMacro && Environment.TickCount64 < macroScanRetryUntil)
            return false;

        if (!changed)
        {
            return true;
        }

        var hotbarModule = RaptureHotbarModule.Instance();
        if (hotbarModule is not null)
        {
            hotbarModule->ReloadAllMacroSlots();
        }

        RefreshAllQuickPanelMacroSlots();
        NotifyActionBarUpdate();
        return true;
    }

    private static bool TryFindMacroCustomIcon
    (
        RaptureMacroModule.Macro* macro,
        out uint                  iconID
    )
    {
        iconID = 0;
        if (macro is null)
        {
            return false;
        }

        for (var index = 0; index < MACRO_LINE_COUNT; index++)
        {
            if (Parser.TryParseCustomIcon(macro->Lines[index].AsSpan(), out iconID))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetSelectedMacroContext
    (
        out AgentMacro* agent,
        out AddonMacro* addon,
        out uint        set,
        out uint        index
    )
    {
        agent = AgentMacro.Instance();
        addon = AddonHelper.GetByName<AddonMacro>("Macro");
        set   = agent is null ? 0 : agent->SelectedMacroSet;
        index = agent is null ? 0 : agent->SelectedMacroIndex;
        return agent is not null && IsMacroAddonVisible(addon) && set < MACRO_PAGE_COUNT && index < MACRO_SLOTS_PER_PAGE;
    }

    private static uint GetCurrentMacroSet()
    {
        var agent = AgentMacro.Instance();
        return agent is null ? MACRO_PAGE_COUNT : agent->SelectedMacroSet;
    }

    private static void ApplyMacroIcon
    (
        AgentMacro*               agent,
        AddonMacro*               addon,
        RaptureMacroModule*       macroModule,
        RaptureMacroModule.Macro* macro,
        uint                      set,
        uint                      index,
        uint                      iconID
    )
    {
        macro->SetIcon(iconID);
        macroModule->SetSavePendingFlag(true, set);
        agent->OpenMacro(set, index);
        ApplyCustomAddonSlotIcon(addon, set, index, iconID);
        ReloadMacroSlots(set, index, MACRO_SLOTS_PER_PAGE);
    }

    internal static uint ResolveNativeMacroIconID
    (
        RaptureMacroModule* macroModule,
        uint                set,
        uint                index
    )
    {
        if (macroModule is null || set >= MACRO_PAGE_COUNT || index >= MACRO_SLOTS_PER_PAGE)
        {
            return 0;
        }

        var uiModule = UIModule.Instance();
        var hotbarModule = RaptureHotbarModule.Instance();
        if (uiModule is null || hotbarModule is null)
        {
            return 0;
        }

        var slotType = RaptureHotbarModule.HotbarSlotType.Empty;
        var rowID = 0u;
        var itemID = 0u;
        if (!macroModule->TryResolveMacroIcon(uiModule, &slotType, &rowID, (int)set, index, &itemID))
        {
            return 0;
        }

        if (slotType == RaptureHotbarModule.HotbarSlotType.Empty || rowID == 0)
        {
            return 0;
        }

        var iconID = hotbarModule->ScratchSlot.GetIconIdForSlot(slotType, rowID);
        return iconID > 0 ? (uint)iconID : 0;
    }

    private static void ApplyCustomAddonSlotIcon
    (
        AddonMacro* addon,
        uint        set,
        uint        index,
        uint        iconID
    )
    {
        if (!IsMacroAddonVisible(addon) || iconID == 0 || GetCurrentMacroSet() != set || index >= MACRO_SLOTS_PER_PAGE)
        {
            return;
        }

        var dragDrop = addon->DragDropComponent[(int)index].Value;
        if (dragDrop is not null)
        {
            if ((uint)dragDrop->GetIconId() != iconID)
            {
                dragDrop->LoadIcon(iconID);
            }

            if (dragDrop->AtkComponentIcon is not null && dragDrop->AtkComponentIcon->AtkComponentBase.OwnerNode is not null)
            {
                dragDrop->AtkComponentIcon->AtkComponentBase.OwnerNode->AtkResNode.ToggleVisibility(true);
            }
        }

        var agent = AgentMacro.Instance();
        if (agent is null || agent->SelectedMacroSet != set || agent->SelectedMacroIndex != index)
        {
            return;
        }

        var preview = (AtkComponentIcon*)addon->GetComponentByNodeId(112);
        if (preview is not null && preview->IconId != iconID)
        {
            preview->LoadIcon(iconID);
        }
    }

    private static uint EncodeMacroCommandID
    (
        uint set,
        uint index
    ) => (set << 8) | index;

    private static void MigrateMacroBindingsToEmptySlot
    (
        uint set,
        uint sourceIndex,
        uint targetIndex
    )
    {
        if (set >= MACRO_PAGE_COUNT ||
            sourceIndex >= MACRO_SLOTS_PER_PAGE ||
            targetIndex >= MACRO_SLOTS_PER_PAGE ||
            sourceIndex == targetIndex)
        {
            return;
        }

        var sourceCommandID = EncodeMacroCommandID(set, sourceIndex);
        var targetCommandID = EncodeMacroCommandID(set, targetIndex);

        var hotbarModule = RaptureHotbarModule.Instance();
        if (hotbarModule is not null)
        {
            var savedChanged = false;
            for (var groupIndex = 0; groupIndex < hotbarModule->SavedHotbars.Length; groupIndex++)
            {
                ref var group = ref hotbarModule->SavedHotbars[groupIndex];
                for (var barIndex = 0; barIndex < group.Hotbars.Length; barIndex++)
                {
                    ref var bar = ref group.Hotbars[barIndex];
                    for (var slotIndex = 0; slotIndex < bar.Slots.Length; slotIndex++)
                    {
                        ref var slot = ref bar.Slots[slotIndex];
                        if (slot.CommandType != RaptureHotbarModule.HotbarSlotType.Macro ||
                            slot.CommandId != sourceCommandID)
                        {
                            continue;
                        }

                        slot.CommandId = targetCommandID;
                        savedChanged   = true;
                    }
                }
            }

            if (savedChanged && hotbarModule->CharacterContentId != 0)
            {
                hotbarModule->HasChanges = true;
            }

            for (var barIndex = 0; barIndex < hotbarModule->Hotbars.Length; barIndex++)
            {
                ref var bar = ref hotbarModule->Hotbars[barIndex];
                for (var slotIndex = 0; slotIndex < bar.Slots.Length; slotIndex++)
                {
                    ref var liveSlot = ref bar.Slots[slotIndex];
                    if (liveSlot.CommandType != RaptureHotbarModule.HotbarSlotType.Macro ||
                        liveSlot.CommandId != sourceCommandID)
                    {
                        continue;
                    }

                    liveSlot.Set(hotbarModule->UIModule, RaptureHotbarModule.HotbarSlotType.Macro, targetCommandID);
                }
            }
        }

        var quickPanelModule = QuickPanelModule.Instance();
        if (quickPanelModule is not null)
        {
            var quickPanelChanged = false;
            for (var panelIndex = 0; panelIndex < QUICK_PANEL_COUNT; panelIndex++)
            {
                GetQuickPanelSlots(quickPanelModule, panelIndex, out var types, out var commandIDs);
                for (var slotIndex = 0; slotIndex < QUICK_PANEL_SLOTS; slotIndex++)
                {
                    if (types[slotIndex] != RaptureHotbarModule.HotbarSlotType.Macro ||
                        commandIDs[slotIndex] != sourceCommandID)
                    {
                        continue;
                    }

                    commandIDs[slotIndex] = targetCommandID;
                    quickPanelChanged     = true;
                }
            }

            if (quickPanelChanged)
            {
                SaveQuickPanelIfChanged(quickPanelModule);
            }
        }

        var activeQuickPanelSlots = GetActiveQuickPanelSlots(out _);
        if (activeQuickPanelSlots is not null)
        {
            for (var slotIndex = 0; slotIndex < QUICK_PANEL_SLOTS; slotIndex++)
            {
                ref var slot = ref activeQuickPanelSlots[slotIndex];
                if (slot.CommandType == RaptureHotbarModule.HotbarSlotType.Macro &&
                    slot.CommandId == sourceCommandID)
                {
                    slot.CommandId = targetCommandID;
                }
            }
        }
    }

    private static bool CaptureQuickPanelMacroMask
    (
        uint       commandID,
        Span<bool> mask
    )
    {
        var quickPanelModule = QuickPanelModule.Instance();
        if (quickPanelModule is null)
        {
            return false;
        }

        var any = false;
        for (var panelIndex = 0; panelIndex < QUICK_PANEL_COUNT; panelIndex++)
        {
            GetQuickPanelSlots(quickPanelModule, panelIndex, out var types, out var commandIDs);
            var baseOffset = panelIndex * QUICK_PANEL_SLOTS;
            for (var slotIndex = 0; slotIndex < QUICK_PANEL_SLOTS; slotIndex++)
            {
                if (types[slotIndex] != RaptureHotbarModule.HotbarSlotType.Macro ||
                    commandIDs[slotIndex] != commandID)
                {
                    continue;
                }

                mask[baseOffset + slotIndex] = true;
                any                          = true;
            }
        }

        return any;
    }

    private static void RestoreQuickPanelMacroMask
    (
        uint               commandID,
        ReadOnlySpan<bool> mask
    )
    {
        var quickPanelModule = QuickPanelModule.Instance();
        if (quickPanelModule is null)
        {
            return;
        }

        var restored = false;
        for (var panelIndex = 0; panelIndex < QUICK_PANEL_COUNT; panelIndex++)
        {
            GetQuickPanelSlots(quickPanelModule, panelIndex, out var types, out var commandIDs);
            var baseOffset = panelIndex * QUICK_PANEL_SLOTS;
            for (var slotIndex = 0; slotIndex < QUICK_PANEL_SLOTS; slotIndex++)
            {
                if (!mask[baseOffset + slotIndex])
                {
                    continue;
                }

                types[slotIndex]      = RaptureHotbarModule.HotbarSlotType.Macro;
                commandIDs[slotIndex] = commandID;
                restored              = true;
            }
        }

        if (restored)
        {
            SaveQuickPanelIfChanged(quickPanelModule);
        }
    }

    private static void SaveQuickPanelIfChanged(QuickPanelModule* quickPanelModule)
    {
        quickPanelModule->HasChanges = true;
        if (quickPanelModule->GetHasChanges())
        {
            quickPanelModule->SaveFile(false);
        }
    }

    private static void GetQuickPanelSlots
    (
        QuickPanelModule*                           quickPanelModule,
        int                                         panelIndex,
        out Span<RaptureHotbarModule.HotbarSlotType> types,
        out Span<uint>                              commandIDs
    )
    {
        switch (panelIndex)
        {
            case 0:
                types      = quickPanelModule->Panel0CommandTypes;
                commandIDs = quickPanelModule->Panel0CommandIds;
                return;
            case 1:
                types      = quickPanelModule->Panel1CommandTypes;
                commandIDs = quickPanelModule->Panel1CommandIds;
                return;
            case 2:
                types      = quickPanelModule->Panel2CommandTypes;
                commandIDs = quickPanelModule->Panel2CommandIds;
                return;
            default:
                types      = quickPanelModule->Panel3CommandTypes;
                commandIDs = quickPanelModule->Panel3CommandIds;
                return;
        }
    }

    private static RaptureHotbarModule.HotbarSlot* GetActiveQuickPanelSlots(out UIModule* uiModule)
    {
        uiModule = UIModule.Instance();
        var agentModule = AgentModule.Instance();
        if (uiModule is null || agentModule is null)
        {
            return null;
        }

        var agent = agentModule->GetAgentByInternalId(AgentId.QuickPanel);
        if (agent is null || !agent->IsAgentActive())
        {
            return null;
        }

        return *(RaptureHotbarModule.HotbarSlot**)((byte*)agent + AGENT_QUICK_PANEL_SLOTS_OFFSET);
    }

    private static void RefreshQuickPanelMacroSlot(uint commandID)
    {
        var slots = GetActiveQuickPanelSlots(out var uiModule);
        if (slots is null)
        {
            return;
        }

        for (var index = 0; index < QUICK_PANEL_SLOTS; index++)
        {
            ref var slot = ref slots[index];
            if (slot.CommandType != RaptureHotbarModule.HotbarSlotType.Macro || slot.CommandId != commandID)
            {
                continue;
            }

            slot.Clear();
            slot.Set(uiModule, RaptureHotbarModule.HotbarSlotType.Macro, commandID);
            slot.UsesGeneralDragDropType = true;
        }
    }

    private static void RefreshAllQuickPanelMacroSlots()
    {
        var slots = GetActiveQuickPanelSlots(out var uiModule);
        if (slots is null)
        {
            return;
        }

        for (var index = 0; index < QUICK_PANEL_SLOTS; index++)
        {
            ref var slot = ref slots[index];
            if (slot.CommandType != RaptureHotbarModule.HotbarSlotType.Macro)
            {
                continue;
            }

            var commandID = slot.CommandId;
            slot.Clear();
            slot.Set(uiModule, RaptureHotbarModule.HotbarSlotType.Macro, commandID);
            slot.UsesGeneralDragDropType = true;
        }
    }

    private static void ReloadMacroSlots
    (
        uint set,
        uint firstIndex,
        uint secondIndex
    )
    {
        if (set >= MACRO_PAGE_COUNT)
        {
            return;
        }

        var hotbarModule = RaptureHotbarModule.Instance();
        if (firstIndex < MACRO_SLOTS_PER_PAGE)
        {
            if (hotbarModule is not null)
            {
                hotbarModule->ReloadMacroSlots((byte)set, (byte)firstIndex);
            }

            RefreshQuickPanelMacroSlot(EncodeMacroCommandID(set, firstIndex));
        }

        if (secondIndex < MACRO_SLOTS_PER_PAGE && secondIndex != firstIndex)
        {
            if (hotbarModule is not null)
            {
                hotbarModule->ReloadMacroSlots((byte)set, (byte)secondIndex);
            }

            RefreshQuickPanelMacroSlot(EncodeMacroCommandID(set, secondIndex));
        }

        NotifyActionBarUpdate();
    }

    private static void NotifyActionBarUpdate()
    {
        var raptureAtkModule = RaptureAtkModule.Instance();
        if (raptureAtkModule is not null)
        {
            raptureAtkModule->AgentUpdateFlag |= RaptureAtkModule.AgentUpdateFlags.ActionBarUpdate;
        }
    }

    private static void RepositionMacroInputNode
    (
        AtkComponentNode* inputComponentNode,
        Vector2           offset
    )
    {
        var collisionNode = (AtkCollisionNode*)inputComponentNode->Component->UldManager.SearchNodeById(20);
        var backgroundNode = (AtkNineGridNode*)inputComponentNode->Component->UldManager.SearchNodeById(19);
        var borderNode = (AtkNineGridNode*)inputComponentNode->Component->UldManager.SearchNodeById(18);
        var remainingLineNode = (AtkTextNode*)inputComponentNode->Component->UldManager.SearchNodeById(17);
        var textInputNode = (AtkTextNode*)inputComponentNode->Component->UldManager.SearchNodeById(16);
        if (collisionNode is null || backgroundNode is null || borderNode is null ||
            textInputNode is null || remainingLineNode is null)
        {
            return;
        }

        var position = Vector2.Zero;
        inputComponentNode->GetPositionFloat(&position.X, &position.Y);
        inputComponentNode->SetPositionFloat(position.X + offset.X, position.Y);
        inputComponentNode->SetWidth((ushort)(inputComponentNode->GetWidth() - offset.X));
        inputComponentNode->SetHeight((ushort)(inputComponentNode->GetHeight() - offset.Y));
        collisionNode->SetWidth((ushort)(collisionNode->GetWidth() - offset.X));
        collisionNode->SetHeight((ushort)(collisionNode->GetHeight() - offset.Y));
        backgroundNode->SetWidth((ushort)(backgroundNode->GetWidth() - offset.X));
        backgroundNode->SetHeight((ushort)(backgroundNode->GetHeight() - offset.Y));
        borderNode->SetWidth((ushort)(borderNode->GetWidth() - offset.X));
        borderNode->SetHeight((ushort)(borderNode->GetHeight() - offset.Y));
        textInputNode->SetWidth((ushort)(textInputNode->GetWidth() - offset.X));
        textInputNode->SetHeight((ushort)(textInputNode->GetHeight() - offset.Y));
        remainingLineNode->GetPositionFloat(&position.X, &position.Y);
        remainingLineNode->SetPositionFloat(position.X, position.Y - offset.Y);
        remainingLineNode->SetWidth((ushort)(remainingLineNode->GetWidth() - offset.X));
    }

    private void ClearMacroUI()
    {
        ClearMacroDropTargets();
        ClearMacroLineNumbers();
        focusMacroRefreshIndex = MACRO_SLOTS_PER_PAGE;
    }

    private readonly struct MacroDropTarget
    {
        public MacroDropTarget
        (
            AtkComponentDragDrop* component,
            DragDropType          originalAcceptedType
        )
        {
            Component            = component;
            OriginalAcceptedType = originalAcceptedType;
        }

        public AtkComponentDragDrop* Component { get; }

        public DragDropType OriginalAcceptedType { get; }
    }

    #region 常量

    private const uint MACRO_PAGE_COUNT = 2;

    private const uint MACRO_SLOTS_PER_PAGE = 100;

    private const int MACRO_LINE_COUNT = 15;

    private const ulong MACRO_EVENT_PASTE = 9;

    private const ulong MACRO_EVENT_CUT = 10;

    private const ulong MACRO_EVENT_DELETE = 12;

    private const ulong MACRO_EVENT_UNDO = 13;

    private const ulong MACRO_EVENT_REDO = 14;

    private const int MACRO_HISTORY_CAPACITY = 17;

    private const int QUICK_PANEL_COUNT = 4;

    private const int QUICK_PANEL_SLOTS = 25;

    // ffxiv_dx11.exe 0x140C805D0 (AgentQuickPanel::ReloadMacroSlots): AgentQuickPanel + 0x28 指向当前激活面板的 HotbarSlot[25]。
    private const int AGENT_QUICK_PANEL_SLOTS_OFFSET = 0x28;

    #endregion

    public sealed class Settings
    {
        public bool Tooltips { get; set; } = true;

        public bool LineNumbers { get; set; } = true;

        public bool DragSwap { get; set; } = true;

        public bool CustomIcons { get; set; } = true;

        public bool EnableMacroQueueing { get; set; } = true;
    }
}
