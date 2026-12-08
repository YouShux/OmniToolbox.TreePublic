using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace OmniToolbox.TreePublic;

public sealed partial class RealItemIcon
{
    private sealed unsafe class RealItemIconShopHandler
    {
        // All AtkValue counts and slot indices are verified directly against CN ffxiv_dx11.exe.i64.
        private static readonly Dictionary<string, ShopLayout> Layouts = new(StringComparer.Ordinal)
        {
            ["ShopExchangeCurrency"]    = new(3325, CountIndex: 4,   MaxItems: 122, ItemIDStartIndex: 1066, IconStartIndex: 212, Stride: 1),
            ["ShopExchangeItem"]        = new(3325, CountIndex: 4,   MaxItems: 122, ItemIDStartIndex: 1066, IconStartIndex: 212, Stride: 1),
            ["GrandCompanyExchange"]    = new(465,  CountIndex: 8,   MaxItems: 40,  ItemIDStartIndex: 425,  IconStartIndex: 65,  Stride: 1),
            ["InclusionShop"]           = new(2939, CountIndex: 298, MaxItems: 146, ItemIDStartIndex: 300,  IconStartIndex: 301, Stride: 18),
            ["FreeShop"]                = new(565,  CountIndex: 76,  MaxItems: 61,  ItemIDStartIndex: 138,  IconStartIndex: 199, Stride: 1),
            ["SkyIslandExchange2"]      = new(461,  CountIndex: 0,   MaxItems: 40,  ItemIDStartIndex: 56,   IconStartIndex: 176, Stride: 1),
            ["TripleTriadCoinExchange"] = new(245,  CountIndex: 3,   MaxItems: 40,  ItemIDStartIndex: 164,  IconStartIndex: 4,   Stride: 1),
        };

        private readonly RealItemIconConfig              config;
        private readonly RealItemIconReplacementResolver resolver;

        public RealItemIconShopHandler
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
            events.Register(AddonEvent.PreSetup, SHOP_ADDON_NAME, OnShop);
            events.Register(AddonEvent.PreRefresh, SHOP_ADDON_NAME, OnShop);

            foreach (var addonName in Layouts.Keys)
            {
                events.Register(AddonEvent.PreSetup, addonName, OnLayoutShop);
                events.Register(AddonEvent.PreRefresh, addonName, OnLayoutShop);
            }
        }

        private void OnShop
        (
            AddonEvent _,
            AddonArgs  args
        )
        {
            if (!config.Shops || !TryGetAtkValues(args, out var values, out var valueCount))
            {
                return;
            }

            if (valueCount < SHOP_MIN_VALUE_COUNT)
            {
                return;
            }

            var addon = (AtkUnitBase*)args.Addon.Address;
            var hasAddonValues = addon != null && addon->AtkValues != null && addon->AtkValuesCount >= SHOP_MIN_VALUE_COUNT;
            var fallbackValues = hasAddonValues ? addon->AtkValues : null;

            if (!TryReadUIntWithFallback(values, fallbackValues, SHOP_TAB_INDEX, out var currentTab))
            {
                return;
            }

            var itemCount = TryReadUIntWithFallback(values, fallbackValues, SHOP_ITEM_COUNT_INDEX, out var rawCount)
                ? (int)Math.Min(rawCount, SHOP_MAX_ITEMS)
                : SHOP_MAX_ITEMS;

            for (var index = 0; index < itemCount; index++)
            {
                var iconIndex = SHOP_ICON_START_INDEX + index;
                ref var iconValue = ref values[iconIndex];
                if (!IsNumericAtkValue(iconValue))
                {
                    continue;
                }

                var rawItemID = ResolveShopRowItemID(currentTab, values, fallbackValues, index);
                if (rawItemID != 0 && resolver.TryResolveShopIconID(rawItemID, config, out var iconID))
                {
                    WriteIconValue(ref iconValue, iconID);
                }
            }
        }

        private void OnLayoutShop
        (
            AddonEvent _,
            AddonArgs  args
        )
        {
            if (!config.Shops ||
                !Layouts.TryGetValue(args.AddonName, out var layout) ||
                !TryGetAtkValues(args, out var values, out var valueCount) ||
                valueCount < layout.MinValueCount)
            {
                return;
            }

            if (!TryReadNumericUInt(values[layout.CountIndex], out var rawCount) || rawCount == 0)
            {
                return;
            }

            var itemCount = (int)Math.Min(rawCount, (uint)layout.MaxItems);
            for (var index = 0; index < itemCount; index++)
            {
                var itemIDIndex = layout.ItemIDStartIndex + index * layout.Stride;
                var iconIndex = layout.IconStartIndex + index * layout.Stride;
                if ((uint)itemIDIndex >= valueCount || (uint)iconIndex >= valueCount)
                {
                    break;
                }

                ref var iconValue = ref values[iconIndex];
                if (!IsNumericAtkValue(iconValue) ||
                    !TryReadNumericUInt(values[itemIDIndex], out var rawItemID) ||
                    rawItemID == 0)
                {
                    continue;
                }

                if (resolver.TryResolveShopIconID(rawItemID, config, out var iconID))
                {
                    WriteIconValue(ref iconValue, iconID);
                }
            }
        }

        private static uint ResolveShopRowItemID
        (
            uint      currentTab,
            AtkValue* values,
            AtkValue* fallbackValues,
            int       index
        )
        {
            var slotIndex = SHOP_ITEM_ID_START_INDEX + index;
            if (currentTab == SHOP_TAB_BUY)
            {
                return TryReadUIntWithFallback(values, fallbackValues, slotIndex, out var rawItemID)
                    ? rawItemID
                    : 0;
            }

            if (currentTab != SHOP_TAB_BUYBACK)
            {
                return 0;
            }

            var proxy = ShopEventHandler.AgentProxy.Instance();
            var handler = proxy == null ? null : proxy->Handler;
            if (handler == null || handler->BuybackCount <= 0)
            {
                return 0;
            }

            var buybackIndex = TryReadUIntWithFallback(values, fallbackValues, slotIndex, out var rawIndex)
                ? (int)rawIndex
                : index;
            if (buybackIndex < 0 ||
                buybackIndex >= handler->BuybackCount ||
                buybackIndex >= handler->Buyback.Length)
            {
                return 0;
            }

            ref readonly var buyback = ref handler->Buyback[buybackIndex];
            if (buyback.ItemId == 0)
            {
                return 0;
            }

            return buyback.ItemId + (buyback.Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) ? HQ_ITEM_ID_OFFSET : 0u);
        }

        private static bool TryGetAtkValues
        (
            AddonArgs    args,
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

        private static bool TryReadUIntWithFallback
        (
            AtkValue* values,
            AtkValue* fallbackValues,
            int       index,
            out uint  result
        )
        {
            if (TryReadNumericUInt(values[index], out result))
            {
                return true;
            }

            return fallbackValues != null && TryReadNumericUInt(fallbackValues[index], out result);
        }

        private static bool TryReadNumericUInt
        (
            in AtkValue value,
            out uint    result
        )
        {
            switch (value.Type)
            {
                case AtkValueType.UInt:
                    result = value.UInt;
                    return true;
                case AtkValueType.Int when value.Int >= 0:
                    result = (uint)value.Int;
                    return true;
                default:
                    result = 0;
                    return false;
            }
        }

        private static bool IsNumericAtkValue(in AtkValue value) =>
            value.Type is AtkValueType.Int or AtkValueType.UInt;

        private static void WriteIconValue
        (
            ref AtkValue target,
            uint         iconID
        )
        {
            if (target.Type == AtkValueType.Int)
            {
                target.SetInt((int)iconID);
            }
            else
            {
                target.SetUInt(iconID);
            }
        }

        private readonly record struct ShopLayout
        (
            uint MinValueCount,
            int  CountIndex,
            int  MaxItems,
            int  ItemIDStartIndex,
            int  IconStartIndex,
            int  Stride
        );

        #region 常量

        private const string SHOP_ADDON_NAME          = "Shop";
        private const uint   SHOP_MIN_VALUE_COUNT     = 625;
        private const int    SHOP_TAB_INDEX           = 0;
        private const uint   SHOP_TAB_BUY             = 0;
        private const uint   SHOP_TAB_BUYBACK         = 1;
        private const int    SHOP_ITEM_COUNT_INDEX    = 2;
        private const int    SHOP_ICON_START_INDEX    = 197;
        private const int    SHOP_ITEM_ID_START_INDEX = 441;
        private const int    SHOP_MAX_ITEMS           = 61;
        private const uint   HQ_ITEM_ID_OFFSET        = 1_000_000;

        #endregion
    }
}
