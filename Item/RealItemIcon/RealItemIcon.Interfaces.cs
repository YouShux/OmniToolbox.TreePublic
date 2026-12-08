using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace OmniToolbox.TreePublic;

public sealed partial class RealItemIcon
{
    private sealed unsafe class RealItemIconInterfaceHandler
    {
        private readonly RealItemIconConfig              config;
        private readonly RealItemIconReplacementResolver resolver;

        public RealItemIconInterfaceHandler
        (
            RealItemIconConfig              config,
            RealItemIconReplacementResolver resolver
        )
        {
            this.config   = config;
            this.resolver = resolver;
        }

        public void Register(AddonEventRegistry events)
        {
            events.Register(AddonEvent.PreRequestedUpdate, ITEM_SEARCH_ADDON_NAME, OnItemSearch);
            events.Register(AddonEvent.PreRefresh, ITEM_SEARCH_ADDON_NAME, OnItemSearch);

            events.Register(AddonEvent.PreSetup, ITEM_SEARCH_RESULT_ADDON_NAME, OnItemSearchResult);
            events.Register(AddonEvent.PreRefresh, ITEM_SEARCH_RESULT_ADDON_NAME, OnItemSearchResult);

            events.Register(AddonEvent.PreRequestedUpdate, RETAINER_SELL_LIST_ADDON_NAME, OnRetainerSellList);
            events.Register(AddonEvent.PreRefresh, RETAINER_SELL_LIST_ADDON_NAME, OnRetainerSellList);

            events.Register(AddonEvent.PreRequestedUpdate, FREE_COMPANY_CHEST_ADDON_NAME, OnFreeCompanyChest);
            events.Register(AddonEvent.PreRefresh, FREE_COMPANY_CHEST_ADDON_NAME, OnFreeCompanyChest);

            events.Register(AddonEvent.PreSetup, LETTER_VIEWER_ADDON_NAME, OnLetterViewer);
            events.Register(AddonEvent.PreRefresh, LETTER_VIEWER_ADDON_NAME, OnLetterViewer);

            events.Register(AddonEvent.PreSetup, LETTER_EDITOR_ADDON_NAME, OnLetterEditor);
            events.Register(AddonEvent.PreRefresh, LETTER_EDITOR_ADDON_NAME, OnLetterEditor);
        }

        public void SyncOpenNumberArrays(bool forceRestore)
        {
            SyncItemSearchArray(enabled: !forceRestore && config.MarketBoard, suppressUpdates: false);
            SyncRetainerSellListArray(enabled: !forceRestore && config.RetainerMarket, suppressUpdates: false);
            SyncFreeCompanyChestArray(enabled: !forceRestore && config.FreeCompanyChest, suppressUpdates: false);
        }

        private void OnItemSearch
        (
            AddonEvent eventType,
            AddonArgs  args
        ) =>
            SyncItemSearchArray(config.MarketBoard, suppressUpdates: true);

        private void OnRetainerSellList
        (
            AddonEvent eventType,
            AddonArgs  args
        ) =>
            SyncRetainerSellListArray(config.RetainerMarket, suppressUpdates: true);

        private void OnFreeCompanyChest
        (
            AddonEvent eventType,
            AddonArgs  args
        ) =>
            SyncFreeCompanyChestArray(config.FreeCompanyChest, suppressUpdates: true);

        private void SyncItemSearchArray
        (
            bool enabled,
            bool suppressUpdates
        )
        {
            var numberArray = GetNumberArray(NumberArrayType.ItemSearch);
            if (numberArray == null || numberArray->IntArray == null || numberArray->Size < ITEM_SEARCH_ARRAY_MIN_SIZE)
            {
                return;
            }

            // Verified in CN ffxiv_dx11.exe.i64 (0x140531e60): 100 entries, itemId = 2 + 4*i, iconId = 3 + 4*i.
            for (var index = 0; index < ITEM_SEARCH_MAX_ENTRIES; index++)
            {
                var baseIndex = ITEM_SEARCH_ENTRY_START + index * ITEM_SEARCH_ENTRY_STRIDE;
                var itemID = (uint)numberArray->IntArray[baseIndex];
                var iconIndex = baseIndex + 1;
                SyncNumberArrayIcon(numberArray, iconIndex, itemID, enabled, suppressUpdates);
            }
        }

        private void SyncRetainerSellListArray
        (
            bool enabled,
            bool suppressUpdates
        )
        {
            var numberArray = GetNumberArray(NumberArrayType.ItemSearch);
            if (numberArray == null || numberArray->IntArray == null || numberArray->Size < RETAINER_SELL_ARRAY_MIN_SIZE)
            {
                return;
            }

            // Verified in CN ffxiv_dx11.exe.i64 (0x140cbaec0): 20 entries, itemId = 1010 + 7*i, iconId = 1011 + 7*i.
            for (var index = 0; index < RETAINER_SELL_MAX_ENTRIES; index++)
            {
                var itemIDIndex = RETAINER_SELL_ITEM_ID_START + index * RETAINER_SELL_ENTRY_STRIDE;
                var iconIndex = RETAINER_SELL_ICON_START + index * RETAINER_SELL_ENTRY_STRIDE;
                var itemID = (uint)numberArray->IntArray[itemIDIndex];
                SyncNumberArrayIcon(numberArray, iconIndex, itemID, enabled, suppressUpdates);
            }
        }

        private void SyncFreeCompanyChestArray
        (
            bool enabled,
            bool suppressUpdates
        )
        {
            var numberArray = GetNumberArray(NumberArrayType.FreeCompanyChest);
            if (numberArray == null || numberArray->IntArray == null)
            {
                return;
            }

            // Verified in CN ffxiv_dx11.exe.i64 (0x140549aa0): active page at AgentFreeCompanyChest+0x51,
            // 50 chest slots written to NumberArray[59]->IntArray[6 * slot].
            var agent = AgentFreeCompanyChest.Instance();
            var manager = InventoryManager.Instance();
            if (agent != null && manager != null && numberArray->Size >= FC_CHEST_SLOTS_ARRAY_MIN_SIZE)
            {
                var page = *((byte*)agent + FC_CHEST_ACTIVE_PAGE_OFFSET);
                if (page < FC_CHEST_PAGE_COUNT)
                {
                    var container = manager->GetInventoryContainer(
                        (InventoryType)((uint)InventoryType.FreeCompanyPage1 + page));
                    if (container != null && container->IsLoaded)
                    {
                        var slotCount = Math.Min(FC_CHEST_SLOTS_PER_PAGE, (int)container->Size);
                        for (var slot = 0; slot < slotCount; slot++)
                        {
                            var item = container->GetInventorySlot(slot);
                            var itemID = item == null ? 0u : item->ItemId;
                            SyncNumberArrayIcon(
                                numberArray,
                                slot * FC_CHEST_SLOT_STRIDE,
                                itemID,
                                enabled,
                                suppressUpdates);
                        }
                    }
                }
            }

            // Verified in CN ffxiv_dx11.exe.i64 (0x140548e40 / 0x14054c500): history log count at [355],
            // entries at icon = 357 + 3*i, itemId = 358 + 3*i.
            if (numberArray->Size > FC_CHEST_LOG_COUNT_INDEX)
            {
                var logCount = numberArray->IntArray[FC_CHEST_LOG_COUNT_INDEX];
                var maxEntries = Math.Min(
                    Math.Max(0, logCount),
                    (numberArray->Size - FC_CHEST_LOG_ICON_START - 1) / FC_CHEST_LOG_STRIDE);
                for (var index = 0; index < maxEntries; index++)
                {
                    var iconIndex = FC_CHEST_LOG_ICON_START + index * FC_CHEST_LOG_STRIDE;
                    var itemIDIndex = iconIndex + 1;
                    if (itemIDIndex >= numberArray->Size)
                    {
                        break;
                    }

                    var itemID = (uint)numberArray->IntArray[itemIDIndex];
                    SyncNumberArrayIcon(numberArray, iconIndex, itemID, enabled, suppressUpdates);
                }
            }
        }

        private void OnItemSearchResult
        (
            AddonEvent eventType,
            AddonArgs  args
        )
        {
            if (!config.MarketBoard || !TryGetAtkValues(args, out var values, out var valueCount))
            {
                return;
            }

            // Verified in CN ffxiv_dx11.exe.i64 (0x1405357c0): PreSetup passes 9 values, [0]=itemId, [1]=iconId.
            if (eventType == AddonEvent.PreSetup)
            {
                if (valueCount >= 2 &&
                    TryReadPositiveInt(values[0], out var setupItemID) &&
                    values[1].Type == AtkValueType.Int &&
                    values[1].Int > 0 &&
                    resolver.TryGetEnabledByItemID(setupItemID, config, out var setupReplacement))
                {
                    values[1].SetInt((int)setupReplacement.IconID);
                }

                return;
            }

            // Verified in CN ffxiv_dx11.exe.i64 (0x140536d30): PreRefresh passes 270 values,
            // [5]=listing count (max 20), listing icons at 10 + 13*i; itemId persists in addon->AtkValues[0].
            if (valueCount < ITEM_SEARCH_RESULT_REFRESH_MIN_SIZE)
            {
                return;
            }

            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null ||
                addon->AtkValues == null ||
                addon->AtkValuesCount < 1 ||
                !TryReadPositiveInt(addon->AtkValues[0], out var itemID) ||
                !resolver.TryGetEnabledByItemID(itemID, config, out var replacement))
            {
                return;
            }

            if (!TryReadPositiveInt(values[ITEM_SEARCH_RESULT_COUNT_INDEX], out var rawCount))
            {
                return;
            }

            var listingCount = (int)Math.Min(rawCount, ITEM_SEARCH_RESULT_MAX_LISTINGS);
            for (var index = 0; index < listingCount; index++)
            {
                var iconIndex = ITEM_SEARCH_RESULT_ICON_START + index * ITEM_SEARCH_RESULT_STRIDE;
                if ((uint)iconIndex >= valueCount)
                {
                    break;
                }

                ref var iconValue = ref values[iconIndex];
                if (iconValue.Type == AtkValueType.Int && iconValue.Int > 0)
                {
                    iconValue.SetInt((int)replacement.IconID);
                }
            }
        }

        private void OnLetterViewer
        (
            AddonEvent _,
            AddonArgs  args
        )
        {
            if (!config.Mail || !TryGetAtkValues(args, out var values, out var valueCount))
            {
                return;
            }

            if (valueCount < LETTER_VIEWER_MIN_VALUE_COUNT)
            {
                return;
            }

            // Verified in CN ffxiv_dx11.exe.i64 (0x14052a240): 41 values, icon = 1 + i, itemId = 31 + i (i = 0..4).
            for (var index = 0; index < MAIL_ATTACHMENT_SLOTS; index++)
            {
                ref var iconValue = ref values[LETTER_VIEWER_ICON_START + index];
                if (iconValue.Type != AtkValueType.UInt || iconValue.UInt is 0 or uint.MaxValue)
                {
                    continue;
                }

                ref readonly var itemIDValue = ref values[LETTER_VIEWER_ITEM_ID_START + index];
                if (itemIDValue.Type == AtkValueType.UInt &&
                    itemIDValue.UInt != 0 &&
                    resolver.TryGetEnabledByItemID(itemIDValue.UInt, config, out var replacement))
                {
                    iconValue.SetUInt(replacement.IconID);
                }
            }
        }

        private void OnLetterEditor
        (
            AddonEvent _,
            AddonArgs  args
        )
        {
            if (!config.Mail || !TryGetAtkValues(args, out var values, out var valueCount))
            {
                return;
            }

            if (valueCount < LETTER_EDITOR_MIN_VALUE_COUNT)
            {
                return;
            }

            var manager = InventoryManager.Instance();
            var container = manager == null ? null : manager->GetInventoryContainer(InventoryType.Mail);
            if (container == null)
            {
                return;
            }

            // Verified in CN ffxiv_dx11.exe.i64 (0x14052ce00): attachment icons at 2 + slot (0..4) from InventoryType.Mail.
            var slotCount = Math.Min(MAIL_ATTACHMENT_SLOTS, (int)container->Size);
            for (var slot = 0; slot < slotCount; slot++)
            {
                ref var iconValue = ref values[LETTER_EDITOR_ICON_START + slot];
                if (iconValue.Type != AtkValueType.UInt || iconValue.UInt is 0 or uint.MaxValue)
                {
                    continue;
                }

                var item = container->GetInventorySlot(slot);
                var itemID = item == null ? 0u : item->ItemId;
                if (itemID != 0 && resolver.TryGetEnabledByItemID(itemID, config, out var replacement))
                {
                    iconValue.SetUInt(replacement.IconID);
                }
            }
        }

        private void SyncNumberArrayIcon
        (
            NumberArrayData* numberArray,
            int              iconIndex,
            uint             itemID,
            bool             enabled,
            bool             suppressUpdates
        )
        {
            if (itemID == 0 || (uint)iconIndex >= (uint)numberArray->Size)
            {
                return;
            }

            var currentIcon = (uint)numberArray->IntArray[iconIndex];
            if (currentIcon is 0 or uint.MaxValue)
            {
                return;
            }

            if (enabled && resolver.TryGetEnabledByItemID(itemID, config, out var replacement))
            {
                if (currentIcon != replacement.IconID)
                {
                    numberArray->SetValue(iconIndex, (int)replacement.IconID, force: false, suppressUpdates: suppressUpdates);
                }

                return;
            }

            if (resolver.TryGetAnyByItemID(itemID, out var disabledReplacement) &&
                disabledReplacement.VanillaIconID != 0 &&
                resolver.IsReplacementIcon(disabledReplacement, currentIcon))
            {
                numberArray->SetValue(iconIndex, (int)disabledReplacement.VanillaIconID, force: false, suppressUpdates: suppressUpdates);
            }
        }

        private static NumberArrayData* GetNumberArray(NumberArrayType type)
        {
            var stage = AtkStage.Instance();
            return stage == null ? null : stage->GetNumberArrayData(type);
        }

        private static bool TryGetAtkValues
        (
            AddonArgs     args,
            out AtkValue* values,
            out uint      valueCount
        )
        {
            switch (args)
            {
                case AddonSetupArgs setupArgs when setupArgs.AtkValues != 0 && setupArgs.AtkValueCount != 0:
                    values     = (AtkValue*)setupArgs.AtkValues;
                    valueCount = setupArgs.AtkValueCount;
                    return true;
                case AddonRefreshArgs refreshArgs when refreshArgs.AtkValues != 0 && refreshArgs.AtkValueCount != 0:
                    values     = (AtkValue*)refreshArgs.AtkValues;
                    valueCount = refreshArgs.AtkValueCount;
                    return true;
                default:
                    values     = null;
                    valueCount = 0;
                    return false;
            }
        }

        private static bool TryReadPositiveInt
        (
            in AtkValue value,
            out uint    result
        )
        {
            if (value.Type == AtkValueType.Int && value.Int > 0)
            {
                result = (uint)value.Int;
                return true;
            }

            if (value.Type == AtkValueType.UInt && value.UInt > 0)
            {
                result = value.UInt;
                return true;
            }

            result = 0;
            return false;
        }

        #region 常量

        private const string ITEM_SEARCH_ADDON_NAME              = "ItemSearch";
        private const string ITEM_SEARCH_RESULT_ADDON_NAME       = "ItemSearchResult";
        private const string RETAINER_SELL_LIST_ADDON_NAME       = "RetainerSellList";
        private const string FREE_COMPANY_CHEST_ADDON_NAME       = "FreeCompanyChest";
        private const string LETTER_VIEWER_ADDON_NAME            = "LetterViewer";
        private const string LETTER_EDITOR_ADDON_NAME            = "LetterEditor";
        private const int    ITEM_SEARCH_ENTRY_START             = 2;
        private const int    ITEM_SEARCH_ENTRY_STRIDE            = 4;
        private const int    ITEM_SEARCH_MAX_ENTRIES             = 100;
        private const int    ITEM_SEARCH_ARRAY_MIN_SIZE          = 402;
        private const int    RETAINER_SELL_ITEM_ID_START         = 1010;
        private const int    RETAINER_SELL_ICON_START            = 1011;
        private const int    RETAINER_SELL_ENTRY_STRIDE          = 7;
        private const int    RETAINER_SELL_MAX_ENTRIES           = 20;
        private const int    RETAINER_SELL_ARRAY_MIN_SIZE        = 1148;
        private const int    FC_CHEST_ACTIVE_PAGE_OFFSET         = 0x51;
        private const int    FC_CHEST_PAGE_COUNT                 = 5;
        private const int    FC_CHEST_SLOTS_PER_PAGE             = 50;
        private const int    FC_CHEST_SLOT_STRIDE                = 6;
        private const int    FC_CHEST_SLOTS_ARRAY_MIN_SIZE       = 300;
        private const int    FC_CHEST_LOG_COUNT_INDEX            = 355;
        private const int    FC_CHEST_LOG_ICON_START             = 357;
        private const int    FC_CHEST_LOG_STRIDE                 = 3;
        private const uint   ITEM_SEARCH_RESULT_REFRESH_MIN_SIZE = 270;
        private const int    ITEM_SEARCH_RESULT_COUNT_INDEX      = 5;
        private const uint   ITEM_SEARCH_RESULT_MAX_LISTINGS     = 20;
        private const int    ITEM_SEARCH_RESULT_ICON_START       = 10;
        private const int    ITEM_SEARCH_RESULT_STRIDE           = 13;
        private const int    MAIL_ATTACHMENT_SLOTS               = 5;
        private const uint   LETTER_VIEWER_MIN_VALUE_COUNT       = 36;
        private const int    LETTER_VIEWER_ICON_START            = 1;
        private const int    LETTER_VIEWER_ITEM_ID_START         = 31;
        private const uint   LETTER_EDITOR_MIN_VALUE_COUNT       = 7;
        private const int    LETTER_EDITOR_ICON_START            = 2;

        #endregion
    }
}
