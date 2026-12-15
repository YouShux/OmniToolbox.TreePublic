using Dalamud.Game.Addon.Lifecycle;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class AutoSortItems(AutoSortItems.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        RequiresPrivateProvider = true,
        Commands =
        [
            new ModuleCommand("Feature.AutoSortItems.CommandDescription", OmniCommandCatalog.Format("sortitems"))
        ]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoSortItemsTitle",
            ["Description"] = "AutoSortItemsDescription",
            ["Feature.AutoSortItems.AddRule"] = "Feature.AutoSortItems.AddRule",
            ["Feature.AutoSortItems.AutoMerge"] = "Feature.AutoSortItems.AutoMerge",
            ["Feature.AutoSortItems.Category.Armoury"] = "Feature.AutoSortItems.Category.Armoury",
            ["Feature.AutoSortItems.Category.Body"] = "Feature.AutoSortItems.Category.Body",
            ["Feature.AutoSortItems.Category.Ears"] = "Feature.AutoSortItems.Category.Ears",
            ["Feature.AutoSortItems.Category.Feet"] = "Feature.AutoSortItems.Category.Feet",
            ["Feature.AutoSortItems.Category.Hands"] = "Feature.AutoSortItems.Category.Hands",
            ["Feature.AutoSortItems.Category.Head"] = "Feature.AutoSortItems.Category.Head",
            ["Feature.AutoSortItems.Category.Inventory"] = "Feature.AutoSortItems.Category.Inventory",
            ["Feature.AutoSortItems.Category.Legs"] = "Feature.AutoSortItems.Category.Legs",
            ["Feature.AutoSortItems.Category.MainHand"] = "Feature.AutoSortItems.Category.MainHand",
            ["Feature.AutoSortItems.Category.Neck"] = "Feature.AutoSortItems.Category.Neck",
            ["Feature.AutoSortItems.Category.OffHand"] = "Feature.AutoSortItems.Category.OffHand",
            ["Feature.AutoSortItems.Category.PremiumSaddlebag"] = "Feature.AutoSortItems.Category.PremiumSaddlebag",
            ["Feature.AutoSortItems.Category.Retainer"] = "Feature.AutoSortItems.Category.Retainer",
            ["Feature.AutoSortItems.Category.Rings"] = "Feature.AutoSortItems.Category.Rings",
            ["Feature.AutoSortItems.Category.Saddlebag"] = "Feature.AutoSortItems.Category.Saddlebag",
            ["Feature.AutoSortItems.Category.Soul"] = "Feature.AutoSortItems.Category.Soul",
            ["Feature.AutoSortItems.Category.Wrists"] = "Feature.AutoSortItems.Category.Wrists",
            ["Feature.AutoSortItems.Column.Actions"] = "Feature.AutoSortItems.Column.Actions",
            ["Feature.AutoSortItems.Column.Category"] = "Feature.AutoSortItems.Column.Category",
            ["Feature.AutoSortItems.Column.Condition"] = "Feature.AutoSortItems.Column.Condition",
            ["Feature.AutoSortItems.CommandDescription"] = "Feature.AutoSortItems.CommandDescription",
            ["Feature.AutoSortItems.Condition.AutoAttack"] = "Feature.AutoSortItems.Condition.AutoAttack",
            ["Feature.AutoSortItems.Condition.BlockRate"] = "Feature.AutoSortItems.Condition.BlockRate",
            ["Feature.AutoSortItems.Condition.BlockStrength"] = "Feature.AutoSortItems.Condition.BlockStrength",
            ["Feature.AutoSortItems.Condition.Category"] = "Feature.AutoSortItems.Condition.Category",
            ["Feature.AutoSortItems.Condition.Control"] = "Feature.AutoSortItems.Condition.Control",
            ["Feature.AutoSortItems.Condition.Craftsmanship"] = "Feature.AutoSortItems.Condition.Craftsmanship",
            ["Feature.AutoSortItems.Condition.Defense"] = "Feature.AutoSortItems.Condition.Defense",
            ["Feature.AutoSortItems.Condition.Delay"] = "Feature.AutoSortItems.Condition.Delay",
            ["Feature.AutoSortItems.Condition.Dexterity"] = "Feature.AutoSortItems.Condition.Dexterity",
            ["Feature.AutoSortItems.Condition.Gathering"] = "Feature.AutoSortItems.Condition.Gathering",
            ["Feature.AutoSortItems.Condition.HQ"] = "Feature.AutoSortItems.Condition.HQ",
            ["Feature.AutoSortItems.Condition.ID"] = "Feature.AutoSortItems.Condition.ID",
            ["Feature.AutoSortItems.Condition.Intelligence"] = "Feature.AutoSortItems.Condition.Intelligence",
            ["Feature.AutoSortItems.Condition.ItemLevel"] = "Feature.AutoSortItems.Condition.ItemLevel",
            ["Feature.AutoSortItems.Condition.Level"] = "Feature.AutoSortItems.Condition.Level",
            ["Feature.AutoSortItems.Condition.MagicalDamage"] = "Feature.AutoSortItems.Condition.MagicalDamage",
            ["Feature.AutoSortItems.Condition.MagicalDefense"] = "Feature.AutoSortItems.Condition.MagicalDefense",
            ["Feature.AutoSortItems.Condition.Materia"] = "Feature.AutoSortItems.Condition.Materia",
            ["Feature.AutoSortItems.Condition.Mind"] = "Feature.AutoSortItems.Condition.Mind",
            ["Feature.AutoSortItems.Condition.Perception"] = "Feature.AutoSortItems.Condition.Perception",
            ["Feature.AutoSortItems.Condition.PhysicalDamage"] = "Feature.AutoSortItems.Condition.PhysicalDamage",
            ["Feature.AutoSortItems.Condition.Spiritbond"] = "Feature.AutoSortItems.Condition.Spiritbond",
            ["Feature.AutoSortItems.Condition.Stack"] = "Feature.AutoSortItems.Condition.Stack",
            ["Feature.AutoSortItems.Condition.Strength"] = "Feature.AutoSortItems.Condition.Strength",
            ["Feature.AutoSortItems.Condition.Vitality"] = "Feature.AutoSortItems.Condition.Vitality",
            ["Feature.AutoSortItems.DeleteRule"] = "Feature.AutoSortItems.DeleteRule",
            ["Feature.AutoSortItems.Order.Ascending"] = "Feature.AutoSortItems.Order.Ascending",
            ["Feature.AutoSortItems.Order.Descending"] = "Feature.AutoSortItems.Order.Descending",
            ["Feature.AutoSortItems.SaddlebagMergeButton"] = "Feature.AutoSortItems.SaddlebagMergeButton",
            ["Feature.AutoSortItems.SaddlebagMergeButtonHelp"] = "Feature.AutoSortItems.SaddlebagMergeButtonHelp",
            ["Feature.AutoSortItems.SaddlebagMergeCompleted"] = "Feature.AutoSortItems.SaddlebagMergeCompleted",
            ["Feature.AutoSortItems.SaddlebagMergeNoMatches"] = "Feature.AutoSortItems.SaddlebagMergeNoMatches",
            ["Feature.AutoSortItems.SaddlebagMergePartial"] = "Feature.AutoSortItems.SaddlebagMergePartial",
            ["Feature.AutoSortItems.SaddlebagMergeTooltip"] = "Feature.AutoSortItems.SaddlebagMergeTooltip",
            ["Feature.AutoSortItems.SaddlebagMergeUnconfirmed"] = "Feature.AutoSortItems.SaddlebagMergeUnconfirmed",
            ["Feature.AutoSortItems.SortArmouryOnJobChange"] = "Feature.AutoSortItems.SortArmouryOnJobChange",
            ["Feature.AutoSortItems.Tab"] = "Feature.AutoSortItems.Tab",
            ["Feature.AutoSortItems.Unset"] = "Feature.AutoSortItems.Unset"
        });

    private static readonly InventoryType[] InventoryContainers        =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4
    ];
    private static readonly InventoryType[] RetainerContainers         =
    [
        InventoryType.RetainerPage1,
        InventoryType.RetainerPage2,
        InventoryType.RetainerPage3,
        InventoryType.RetainerPage4,
        InventoryType.RetainerPage5,
        InventoryType.RetainerPage6,
        InventoryType.RetainerPage7
    ];
    private static readonly InventoryType[] SaddlebagContainers        =
    [
        InventoryType.SaddleBag1,
        InventoryType.SaddleBag2
    ];
    private static readonly InventoryType[] PremiumSaddlebagContainers =
    [
        InventoryType.PremiumSaddleBag1,
        InventoryType.PremiumSaddleBag2
    ];
    internal static readonly RuleOption[]   Categories                 =
    [
        new("inventory", 257, "Feature.AutoSortItems.Category.Inventory"),
        new("retainer", 261, "Feature.AutoSortItems.Category.Retainer"),
        new("armoury", 259, "Feature.AutoSortItems.Category.Armoury"),
        new("saddlebag", 467, "Feature.AutoSortItems.Category.Saddlebag"),
        new("rightsaddlebag", 469, "Feature.AutoSortItems.Category.PremiumSaddlebag"),
        new("mh", 26, "Feature.AutoSortItems.Category.MainHand"),
        new("oh", 28, "Feature.AutoSortItems.Category.OffHand"),
        new("head", 37, "Feature.AutoSortItems.Category.Head"),
        new("body", 41, "Feature.AutoSortItems.Category.Body"),
        new("hands", 47, "Feature.AutoSortItems.Category.Hands"),
        new("legs", 45, "Feature.AutoSortItems.Category.Legs"),
        new("feet", 49, "Feature.AutoSortItems.Category.Feet"),
        new("neck", 53, "Feature.AutoSortItems.Category.Neck"),
        new("ears", 285, "Feature.AutoSortItems.Category.Ears"),
        new("wrists", 287, "Feature.AutoSortItems.Category.Wrists"),
        new("rings", 289, "Feature.AutoSortItems.Category.Rings"),
        new("soul", 291, "Feature.AutoSortItems.Category.Soul")
    ];
    internal static readonly RuleOption[]   Conditions                 =
    [
        new("id", 271, "Feature.AutoSortItems.Condition.ID"),
        new("spiritbond", 275, "Feature.AutoSortItems.Condition.Spiritbond"),
        new("category", 263, "Feature.AutoSortItems.Condition.Category"),
        new("lv", 265, "Feature.AutoSortItems.Condition.Level"),
        new("ilv", 267, "Feature.AutoSortItems.Condition.ItemLevel"),
        new("stack", 269, "Feature.AutoSortItems.Condition.Stack"),
        new("hq", 277, "Feature.AutoSortItems.Condition.HQ"),
        new("materia", 279, "Feature.AutoSortItems.Condition.Materia"),
        new("pdamage", 293, "Feature.AutoSortItems.Condition.PhysicalDamage"),
        new("mdamage", 295, "Feature.AutoSortItems.Condition.MagicalDamage"),
        new("delay", 297, "Feature.AutoSortItems.Condition.Delay"),
        new("autoattack", 299, "Feature.AutoSortItems.Condition.AutoAttack"),
        new("blockrate", 301, "Feature.AutoSortItems.Condition.BlockRate"),
        new("blockstrength", 303, "Feature.AutoSortItems.Condition.BlockStrength"),
        new("defense", 305, "Feature.AutoSortItems.Condition.Defense"),
        new("mdefense", 307, "Feature.AutoSortItems.Condition.MagicalDefense"),
        new("str", 309, "Feature.AutoSortItems.Condition.Strength"),
        new("dex", 311, "Feature.AutoSortItems.Condition.Dexterity"),
        new("vit", 313, "Feature.AutoSortItems.Condition.Vitality"),
        new("int", 315, "Feature.AutoSortItems.Condition.Intelligence"),
        new("mnd", 317, "Feature.AutoSortItems.Condition.Mind"),
        new("craftsmanship", 321, "Feature.AutoSortItems.Condition.Craftsmanship"),
        new("control", 323, "Feature.AutoSortItems.Condition.Control"),
        new("gathering", 325, "Feature.AutoSortItems.Condition.Gathering"),
        new("perception", 327, "Feature.AutoSortItems.Condition.Perception")
    ];
    internal static readonly RuleOption[]   Orders                     =
    [
        new("des", 283, "Feature.AutoSortItems.Order.Descending"),
        new("asc", 281, "Feature.AutoSortItems.Order.Ascending")
    ];

    private readonly Panel panel = new();
    private readonly HashSet<string> queuedCategories = new(StringComparer.Ordinal);
    private TaskHelper?              taskHelper;
    private AddonEventRegistry?      addonEvents;
    private Func<bool>?              pendingMergeCompletion;
    private bool                     retainerTransferActive;
    private bool                     saddlebagMergeActive;
    private bool                     sortFailed;

    protected override void OnStart(FeatureLifetime activation)
    {
        activation.OnStopping(() => DalamudServices.ClientState.ClassJobChanged -= OnClassJobChanged);
        activation.OnStopping(() => addonEvents?.Dispose());

        EnsureRules(config);
        EnsureTaskHelper();
        addonEvents = new(DalamudServices.AddonLifecycle);
        RegisterAutoSortAddon("ArmouryBoard", () => QueueArmoury());
        RegisterAutoSortAddon("Inventory", () => QueueCategory("inventory"));
        RegisterAutoSortAddon("InventoryLarge", () => QueueCategory("inventory"));
        RegisterAutoSortAddon("InventoryExpansion", () => QueueCategory("inventory"));
        RegisterAutoSortAddon("InventoryRetainer", () => QueueCategory("retainer"));
        RegisterAutoSortAddon("InventoryRetainerLarge", () => QueueCategory("retainer"));
        RegisterAutoSortAddon("InventoryBuddy", () => QueueSaddlebags());
        RegisterAutoSortAddon("InventoryBuddy2", () => QueueSaddlebags());
        InitializeSaddlebagMerge(activation);
        DalamudServices.ClientState.ClassJobChanged += OnClassJobChanged;
    }

    protected override void OnStop()
    {
        addonEvents = null;
        taskHelper?.Abort();
        taskHelper = null;
        queuedCategories.Clear();
        pendingMergeCompletion = null;
        retainerTransferActive = false;
        saddlebagMergeActive = false;
        sortFailed = false;
    }

    protected override bool OnInterruptAutomation()
    {
        if (!saddlebagMergeActive)
            return false;

        StopSaddlebagMerge();
        return true;
    }

    protected override void OnDestroy()
    {
        taskHelper = null;
        queuedCategories.Clear();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings() => panel.Draw(config);

    public void RequestSort()
    {
        if (!IsEnabled || Activation.IsStopping || saddlebagMergeActive)
            return;

        EnsureRules(config);
        EnsureTaskHelper();
        taskHelper!.Abort();
        queuedCategories.Clear();
        if (IsCategoryVisible("retainer"))
        {
            QueueCategory("retainer", manual: true);
            return;
        }

        if (IsCategoryVisible("saddlebag"))
        {
            if (IsCategoryVisible("inventory"))
            {
                QueueCategory("inventory", manual: true);
            }

            QueueSaddlebags(manual: true);
            return;
        }

        QueueAllEnabled(manual: true);
    }

    internal bool BeginRetainerTransfer()
    {
        if (!IsEnabled || Activation.IsStopping)
            return true;

        if (!retainerTransferActive)
        {
            retainerTransferActive = true;
            taskHelper?.Abort();
            queuedCategories.Clear();
        }
        var module = ItemOrderModule.Instance();
        return module is not null && !IsInventoryUpdatePending() &&
               !IsBusy(module->InventorySorter) && !IsBusy(GetActiveRetainerSorter(module));
    }

    internal void EndRetainerTransfer(bool sort)
    {
        if (!retainerTransferActive)
            return;

        retainerTransferActive = false;
        if (!sort || !IsEnabled || Activation.IsStopping)
            return;

        sortFailed = false;
        QueueCategory("inventory");
        QueueCategory("retainer");
    }

    internal bool IsRetainerSortPending => IsEnabled &&
        (queuedCategories.Contains("inventory") || queuedCategories.Contains("retainer"));

    internal bool HasSortFailed => IsEnabled && sortFailed;

    private void EnsureTaskHelper()
    {
        if (taskHelper is not null)
            return;

        taskHelper = new()
        {
            RetryIntervalMS = 100,
            TimeoutMS = SORT_TIMEOUT_MS
        };
        Activation.Add(taskHelper);
        taskHelper.TaskTimeout += _ => OnSortFailed();
        taskHelper.TaskGetException += _ => OnSortFailed();
    }

    private void OnSortFailed()
    {
        queuedCategories.Clear();
        pendingMergeCompletion = null;
        saddlebagMergeActive   = false;
        sortFailed             = true;
    }

    private void RegisterAutoSortAddon
    (
        string        addonName,
        System.Action queueAction
    )
    {
        addonEvents!.Register(AddonEvent.PostSetup, addonName, (_, _) => queueAction());
        addonEvents.Register(AddonEvent.PostShow, addonName, (_, _) => queueAction());
        if (IsAddonVisible(addonName))
            queueAction();
    }

    private void OnClassJobChanged(uint _)
    {
        if (config.SortArmouryOnJobChange && IsAddonVisible("ArmouryBoard"))
        {
            QueueArmoury();
        }
    }

    private void QueueAllEnabled(bool manual)
    {
        EnsureRules(config);
        foreach (var category in config.Rules!
                     .Where(rule => rule.Category is not null)
                     .Select(rule => rule.Category!)
                     .Distinct(StringComparer.Ordinal)
                     .ToArray())
        {
            if (IsCategoryEnabled(category) &&
                (category == "inventory" || IsArmouryCategory(category) || IsCategoryVisible(category)))
            {
                QueueCategory(category, manual: manual);
            }
        }
    }

    private void QueueArmoury()
    {
        EnsureRules(config);
        foreach (var category in config.Rules!
                     .Where(rule => rule.Category is not null && IsArmouryCategory(rule.Category))
                     .Select(rule => rule.Category!)
                     .Distinct(StringComparer.Ordinal)
                     .Where(IsCategoryEnabled))
        {
            QueueCategory(category);
        }
    }

    private void QueueSaddlebags
    (
        bool manual = false,
        bool executeWhenNoRules = false
    )
    {
        EnsureRules(config);
        var queued = new HashSet<string>(StringComparer.Ordinal);
        foreach (var category in config.Rules!
                     .Where(rule => rule.Category is "saddlebag" or "rightsaddlebag")
                     .Select(rule => rule.Category!)
                     .Distinct(StringComparer.Ordinal)
                     .Where(IsCategoryEnabled))
        {
            QueueCategory(category, manual: manual, executeWhenNoRules: executeWhenNoRules);
            queued.Add(category);
        }

        if (queued.Add("saddlebag"))
        {
            QueueCategory("saddlebag", manual: manual, executeWhenNoRules: executeWhenNoRules);
        }

        if (queued.Add("rightsaddlebag"))
        {
            QueueCategory("rightsaddlebag", manual: manual, executeWhenNoRules: executeWhenNoRules);
        }
    }

    private void QueueCategory
    (
        string category,
        bool   manual = false,
        bool   executeWhenNoRules = false
    )
    {
        if (taskHelper is null || Activation.IsStopping)
            return;

        EnsureRules(config);
        var playerState = PlayerState.Instance();
        if (category == "rightsaddlebag" &&
            (playerState is null || !playerState->HasPremiumSaddlebag))
        {
            return;
        }

        if (!queuedCategories.Add(category))
        {
            return;
        }

        var rules = config.Rules!
            .Where(rule => string.Equals(rule.Category, category, StringComparison.Ordinal))
            .ToArray();
        if (rules.Length > 0 && !rules.Any(rule => rule.Enabled))
        {
            queuedCategories.Remove(category);
            return;
        }

        var shouldMerge = config.AutoMerge && GetMergeContainers(category) is not null;
        var shouldSort = rules.Length > 0 || category == "retainer" || executeWhenNoRules;
        if (!shouldSort && !shouldMerge)
        {
            queuedCategories.Remove(category);
            return;
        }

        if (shouldMerge)
        {
            taskHelper.Enqueue(
                () => MergeNext(category, manual),
                $"Merge stacks {category}");
        }

        if (shouldSort)
        {
            taskHelper.Enqueue(() => StartSort(category, rules, manual), $"Start sort {category}");
        }

        taskHelper.Enqueue(() => FinishSort(category), $"Finish sort {category}");
    }

    private bool StartSort
    (
        string                       category,
        IReadOnlyList<Settings.Rule> rules,
        bool                         manual
    )
    {
        if (category is "retainer" or "saddlebag" or "rightsaddlebag" && !IsCategoryVisible(category))
            return true;

        if (!CanSort(category, manual))
        {
            return false;
        }

        var categoryCommand = GetCommand(Categories, category);
        if (string.IsNullOrEmpty(categoryCommand))
        {
            return true;
        }

        if (rules.Count > 0)
        {
            ChatManager.Instance().SendCommand($"/itemsort clear {categoryCommand}");
            foreach (var rule in rules.Where(rule => rule.Enabled))
            {
                var condition = GetCommand(Conditions, rule.Condition);
                var order = GetCommand(Orders, rule.Order);
                if (!string.IsNullOrEmpty(condition) && !string.IsNullOrEmpty(order))
                {
                    ChatManager.Instance().SendCommand($"/itemsort condition {categoryCommand} {condition} {order}");
                }
            }

            if (IsCategoryTabbed(category))
            {
                var tab = GetCommand(273);
                if (!string.IsNullOrEmpty(tab))
                {
                    ChatManager.Instance().SendCommand($"/itemsort condition {categoryCommand} {tab}");
                }
            }
        }

        ChatManager.Instance().SendCommand($"/itemsort execute {categoryCommand}");
        return true;
    }

    private bool MergeNext
    (
        string category,
        bool   manual
    )
    {
        if (category is "retainer" or "saddlebag" or "rightsaddlebag" && !IsCategoryVisible(category))
        {
            pendingMergeCompletion = null;
            return true;
        }

        if (!CanSort(category, manual))
        {
            return false;
        }

        var containers = GetMergeContainers(category);
        if (containers is null)
        {
            return true;
        }

        var manager = InventoryManager.Instance();
        if (manager is null)
        {
            return true;
        }

        for (var sourceIndex = 0; sourceIndex < containers.Length; sourceIndex++)
        {
            var sourceContainer = manager->GetInventoryContainer(containers[sourceIndex]);
            if (sourceContainer is null || !sourceContainer->IsLoaded)
            {
                continue;
            }

            for (var sourceSlotIndex = 0; sourceSlotIndex < sourceContainer->Size; sourceSlotIndex++)
            {
                var source = sourceContainer->GetInventorySlot(sourceSlotIndex);
                if (!TryGetMergeSource(source, out var stackSize))
                {
                    continue;
                }

                for (var targetIndex = 0; targetIndex < containers.Length; targetIndex++)
                {
                    var targetContainer = manager->GetInventoryContainer(containers[targetIndex]);
                    if (targetContainer is null || !targetContainer->IsLoaded)
                    {
                        continue;
                    }

                    for (var targetSlotIndex = 0; targetSlotIndex < targetContainer->Size; targetSlotIndex++)
                    {
                        var target = targetContainer->GetInventorySlot(targetSlotIndex);
                        if (target is null ||
                            (sourceContainer == targetContainer && source->Slot == target->Slot) ||
                            !IsSameStack(source, target) ||
                            target->Quantity >= stackSize)
                        {
                            continue;
                        }

                        var sourceState = SlotState.Capture(containers[sourceIndex], source);
                        var targetState = SlotState.Capture(containers[targetIndex], target);
                        var result = manager->MoveItemSlot(
                                containers[sourceIndex],
                                (ushort)source->Slot,
                                containers[targetIndex],
                                (ushort)target->Slot,
                                true);
                        if (result == 0)
                        {
                            pendingMergeCompletion = () => sourceState.HasChanged() && targetState.HasChanged();
                            return false;
                        }
                    }
                }
            }
        }

        return true;
    }

    private bool FinishSort(string category)
    {
        if ((category == "inventory" || IsCategoryVisible(category)) && !CanSort(category, true))
            return false;

        queuedCategories.Remove(category);
        return true;
    }

    private bool IsInventoryUpdatePending()
    {
        var manager = InventoryManager.Instance();
        if (manager is null)
            return true;

        foreach (ref var operation in manager->PendingOperations)
        {
            if (!operation.IsEmpty)
                return true;
        }

        if (pendingMergeCompletion is null)
            return false;

        if (!pendingMergeCompletion())
            return true;

        pendingMergeCompletion = null;
        return false;
    }

    private static bool TryGetMergeSource
    (
        InventoryItem* item,
        out uint       stackSize
    )
    {
        stackSize = 0;
        if (item is null ||
            item->ItemId == 0 ||
            item->Flags.HasFlag(InventoryItem.ItemFlags.Collectable) ||
            !LuminaGetter.TryGetRow<Item>(item->GetBaseItemId(), out var itemData))
        {
            return false;
        }

        stackSize = itemData.StackSize;
        return stackSize > 1 && item->Quantity < stackSize;
    }

    private static bool IsSameStack
    (
        InventoryItem* left,
        InventoryItem* right
    ) =>
        right is not null &&
        right->ItemId != 0 &&
        !right->Flags.HasFlag(InventoryItem.ItemFlags.Collectable) &&
        left->ItemId == right->ItemId &&
        left->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) ==
        right->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);

    private bool CanSort
    (
        string category,
        bool   manual
    )
    {
        if (Activation.IsStopping || !GameState.IsLoggedIn ||
            !DalamudServices.ClientState.IsLoggedIn ||
            DalamudServices.ObjectTable.LocalPlayer is null)
        {
            return false;
        }

        if (!UIModule.IsScreenReady())
        {
            return false;
        }

        if (category is "inventory" or "retainer" && retainerTransferActive ||
            category is "inventory" or "saddlebag" or "rightsaddlebag" && saddlebagMergeActive ||
            IsInventoryUpdatePending())
            return false;

        var isVisibleInventoryInteraction =
            category is "inventory" or "retainer" or "saddlebag" or "rightsaddlebag" && IsCategoryVisible(category) ||
            category == "inventory" && IsCategoryVisible("retainer");
        if (!manual && !isVisibleInventoryInteraction && DalamudServices.Condition.IsOccupiedInEvent)
        {
            return false;
        }

        if (!manual && !isVisibleInventoryInteraction && !DalamudServices.Condition.IsIdle)
        {
            return false;
        }

        if (!IsInValidZone(manual))
        {
            return false;
        }

        if (category is "retainer" or "saddlebag" or "rightsaddlebag" &&
            !IsCategoryVisible(category))
        {
            return false;
        }

        var module = ItemOrderModule.Instance();
        if (module is null)
        {
            return false;
        }

        if (IsArmouryCategory(category))
        {
            if (module->IsSavePending)
            {
                return false;
            }

            if (IsBusy(module->ArmouryMainHandSorter) ||
                IsBusy(module->ArmouryHeadSorter) ||
                IsBusy(module->ArmouryBodySorter) ||
                IsBusy(module->ArmouryHandsSorter) ||
                IsBusy(module->ArmouryLegsSorter) ||
                IsBusy(module->ArmouryFeetSorter) ||
                IsBusy(module->ArmouryOffHandSorter) ||
                IsBusy(module->ArmouryEarsSorter) ||
                IsBusy(module->ArmouryNeckSorter) ||
                IsBusy(module->ArmouryWristsSorter) ||
                IsBusy(module->ArmouryRingsSorter) ||
                IsBusy(module->ArmourySoulCrystalSorter))
            {
                return false;
            }

            return true;
        }

        var sorter = category switch
        {
            "inventory" => module->InventorySorter,
            "retainer" => GetActiveRetainerSorter(module),
            "saddlebag" => module->SaddleBagSorter,
            "rightsaddlebag" => module->PremiumSaddleBagSorter,
            _ => null
        };
        if (sorter is null || !IsSorterReady(category, sorter))
        {
            return false;
        }

        if (sorter->SortFunctionIndex != -1)
        {
            return false;
        }

        return true;
    }

    private static ItemOrderModuleSorter* GetActiveRetainerSorter(ItemOrderModule* itemOrderModule)
    {
        var retainerID = itemOrderModule->ActiveRetainerId;
        return retainerID != 0 &&
               itemOrderModule->RetainerSorter.TryGetValue(retainerID, out var sorter, false)
            ? sorter.Value
            : null;
    }

    private static bool IsBusy(ItemOrderModuleSorter* sorter) =>
        sorter is not null && sorter->SortFunctionIndex != -1;

    private static bool IsSorterReady(string category, ItemOrderModuleSorter* sorter)
    {
        var containers = GetMergeContainers(category);
        var manager = InventoryManager.Instance();
        if (containers is null || manager is null)
        {
            return false;
        }

        var slotCount = 0;
        for (var index = 0; index < containers.Length; index++)
        {
            var container = manager->GetInventoryContainer(containers[index]);
            if (container is null || !container->IsLoaded || container->Items is null)
            {
                return false;
            }
            slotCount += container->Size;
        }

        return sorter->ItemsPerPage > 0 && sorter->Items.Count == slotCount;
    }

    private static bool IsInValidZone(bool manual) =>
        GameState.Map != 0 &&
        GameState.TerritoryType != 0 &&
        (manual || !GameState.IsInPVPArea && GameState.ContentFinderCondition == 0);

    private static bool IsAddonVisible(string addonName) =>
        AddonHelper.TryGetByName(addonName, out var addon) && addon->IsVisible;

    private static bool IsCategoryVisible(string category) => category switch
    {
        "retainer" => IsAddonVisible("InventoryRetainer") || IsAddonVisible("InventoryRetainerLarge"),
        "saddlebag" or "rightsaddlebag" =>
            IsAddonVisible("InventoryBuddy") || IsAddonVisible("InventoryBuddy2"),
        "inventory" =>
            IsAddonVisible("Inventory") || IsAddonVisible("InventoryLarge") || IsAddonVisible("InventoryExpansion"),
        _ => IsAddonVisible(GetAddonName(category))
    };

    private static string GetAddonName(string category) => category switch
    {
        _ when IsArmouryCategory(category) => "ArmouryBoard",
        "retainer" => "InventoryRetainer",
        "saddlebag" or "rightsaddlebag" => "InventoryBuddy",
        _ => "Inventory"
    };

    private static bool IsArmouryCategory(string category) => category is
        "armoury" or "mh" or "oh" or "head" or "body" or "hands" or "legs" or "feet" or
        "neck" or "ears" or "wrists" or "rings" or "soul";

    internal static bool SupportsTab(string category) => category is
        "inventory" or "retainer" or "saddlebag" or "rightsaddlebag";

    private static InventoryType[]? GetMergeContainers(string category) => category switch
    {
        "inventory" => InventoryContainers,
        "retainer" => RetainerContainers,
        "saddlebag" => SaddlebagContainers,
        "rightsaddlebag" => PremiumSaddlebagContainers,
        _ => null
    };

    private static string GetCommand
    (
        IEnumerable<RuleOption> options,
        string?                 key
    )
    {
        var option = options.FirstOrDefault(option => string.Equals(option.Key, key, StringComparison.Ordinal));
        if (option is null)
        {
            return string.Empty;
        }

        return GetCommand(option.RowID);
    }

    private static string GetCommand(uint rowID) => LuminaGetter.TryGetRow<TextCommandParam>(rowID, out var row)
            ? row.Param.ToString().ToLowerInvariant()
            : string.Empty;

    private bool IsCategoryTabbed(string category) =>
        SupportsTab(category) &&
        (config.CategoryHeaders?.FirstOrDefault(header => header.Category == category)?.Tab ??
         category is "inventory" or "saddlebag" or "rightsaddlebag");

    private bool IsCategoryEnabled(string category) =>
        config.Rules!.Any(rule =>
            rule.Enabled && string.Equals(rule.Category, category, StringComparison.Ordinal));

    internal static void EnsureRules(Settings config)
    {
        config.Rules ??= CreateDefaultRules();
        if (config.CategoryHeaders is null)
        {
            config.CategoryHeaders = CreateDefaultCategoryHeaders();
            return;
        }

        if (!config.CategoryHeaders.Any(header => header.Category == "inventory"))
        {
            config.CategoryHeaders.Add(new("inventory", true));
        }

        if (!config.CategoryHeaders.Any(header => header.Category == "saddlebag"))
        {
            config.CategoryHeaders.Add(new("saddlebag", true));
        }

        if (!config.CategoryHeaders.Any(header => header.Category == "rightsaddlebag"))
        {
            config.CategoryHeaders.Add(new("rightsaddlebag", true));
        }
    }

    private static List<Settings.Rule> CreateDefaultRules() =>
    [
        new(true, "armoury", "id", "asc"),
        new(true, "armoury", "lv", "asc"),
        new(true, "armoury", "category", "asc"),
        new(true, "inventory", "hq", "asc"),
        new(true, "inventory", "id", "asc"),
        new(true, "inventory", "lv", "asc"),
        new(true, "inventory", "category", "asc"),
        new(true, "saddlebag", "hq", "asc"),
        new(true, "saddlebag", "id", "asc"),
        new(true, "saddlebag", "lv", "asc"),
        new(true, "saddlebag", "category", "asc")
    ];

    private static List<Settings.CategoryHeader> CreateDefaultCategoryHeaders() =>
    [
        new("inventory", true),
        new("saddlebag", true),
        new("rightsaddlebag", true)
    ];

    internal sealed record RuleOption
    (
        string Key,
        uint   RowID,
        string LocalizationKey
    );

    private readonly record struct SlotState(InventoryType Container, ushort Slot, uint ItemID, int Quantity)
    {
        public static SlotState Capture(InventoryType container, InventoryItem* item) =>
            new(container, (ushort)item->Slot, item->ItemId, item->Quantity);

        public bool HasChanged()
        {
            var manager = InventoryManager.Instance();
            var container = manager is null ? null : manager->GetInventoryContainer(Container);
            var item = container is null || !container->IsLoaded ? null : container->GetInventorySlot(Slot);
            return item is not null && (item->ItemId != ItemID || item->Quantity != Quantity);
        }
    }

    #region 常量

    private const int SORT_TIMEOUT_MS = 60_000;

    #endregion

    public sealed class Settings
    {
        public List<Rule>? Rules { get; set; }

        public List<CategoryHeader>? CategoryHeaders { get; set; }

        public bool SortArmouryOnJobChange { get; set; } = true;

        public bool AutoMerge { get; set; } = true;

        public bool ShowSaddlebagMergeButton { get; set; } = true;

        public sealed record Rule
        (
            bool    Enabled = true,
            string? Category = null,
            string? Condition = null,
            string? Order = null
        );

        public sealed record CategoryHeader
        (
            string Category,
            bool   Tab = false
        );

    }
}
