using Dalamud.Utility;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using GameControl = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;

namespace OmniToolbox.TreePublic;

public sealed partial class RealItemIcon
{
    private enum ReplacementKind
    {
        None,
        FacewearGlasses,
        Hairstyle,
        MountWhistle,
        EmoteBook
    }

    private readonly record struct RealItemIconReplacement
    (
        ReplacementKind Kind,
        uint            IconID,
        uint            VanillaIconID,
        uint            GlassesID  = 0,
        uint            UnlockLink = 0
    );

    private sealed unsafe class RealItemIconReplacementResolver
    {
        private readonly Dictionary<uint, RealItemIconReplacement>                replacementsByItemID          = [];
        private readonly Dictionary<uint, RealItemIconReplacement>                replacementsByGlassesID       = [];
        private readonly Dictionary<uint, Glasses>                                glassesByID                   = [];
        private readonly Dictionary<(byte Tribe, byte Gender), Dictionary<uint, uint>> hairstyleIconsByTribeGender = [];
        private readonly Dictionary<uint, HashSet<uint>>                          hairstyleIconsByUnlockLink    = [];
        private readonly Dictionary<uint, bool>                                   unlockedByGlassesID           = [];
        private DateTime                                                          unlockFrame;
        private ulong                                                             unlockContentID;

        public RealItemIconReplacementResolver()
        {
            foreach (var glasses in LuminaGetter.Get<Glasses>())
            {
                if (glasses.RowId != 0 && glasses.Icon > 0)
                {
                    glassesByID[glasses.RowId] = glasses;
                }
            }

            var hairstyleFallbackIconByUnlockLink = new Dictionary<uint, uint>();
            foreach (var hairMakeType in LuminaGetter.Get<HairMakeType>())
            {
                var tribe = (byte)hairMakeType.Tribe.RowId;
                var gender = (byte)hairMakeType.Gender;
                if (!hairstyleIconsByTribeGender.TryGetValue((tribe, gender), out var tribeMap))
                {
                    tribeMap = [];
                    hairstyleIconsByTribeGender[(tribe, gender)] = tribeMap;
                }

                foreach (var rowID in hairMakeType.CharaMakeStruct[0].SubMenuParam)
                {
                    if (rowID == 0 ||
                        !LuminaGetter.TryGetRow<CharaMakeCustomize>(rowID, out var customize) ||
                        customize.UnlockLink == 0 ||
                        customize.Icon is 0 or PLACEHOLDER_HAIRSTYLE_ICON)
                    {
                        continue;
                    }

                    tribeMap.TryAdd(customize.UnlockLink, customize.Icon);
                    hairstyleFallbackIconByUnlockLink.TryAdd(customize.UnlockLink, customize.Icon);
                    if (!hairstyleIconsByUnlockLink.TryGetValue(customize.UnlockLink, out var allIcons))
                    {
                        allIcons = [];
                        hairstyleIconsByUnlockLink[customize.UnlockLink] = allIcons;
                    }

                    allIcons.Add(customize.Icon);
                }
            }

            var emoteIconByUnlockLink = new Dictionary<uint, uint>();
            foreach (var emote in LuminaGetter.Get<Emote>())
            {
                if (emote.RowId != 0 && emote.UnlockLink != 0 && emote.Icon != 0)
                {
                    emoteIconByUnlockLink.TryAdd(emote.UnlockLink, emote.Icon);
                }
            }

            foreach (var item in LuminaGetter.Get<Item>())
            {
                if (item.RowId == 0 || !item.ItemAction.IsValid)
                {
                    continue;
                }

                var action = item.ItemAction.Value;
                switch (action.Action.RowId)
                {
                    case GLASSES_ITEM_ACTION_TYPE:
                    {
                        if (!glassesByID.TryGetValue(item.AdditionalData.RowId, out var glasses))
                        {
                            break;
                        }

                        var replacement = new RealItemIconReplacement(
                            ReplacementKind.FacewearGlasses,
                            (uint)glasses.Icon,
                            item.Icon,
                            glasses.RowId);
                        replacementsByItemID[item.RowId]       = replacement;
                        replacementsByGlassesID[glasses.RowId] = replacement;
                        break;
                    }
                    case MOUNT_ITEM_ACTION_TYPE:
                    {
                        var mountID = (uint)action.Data[0];
                        if (mountID == 0 ||
                            !LuminaGetter.TryGetRow<Mount>(mountID, out var mount) ||
                            mount.Icon == 0)
                        {
                            break;
                        }

                        replacementsByItemID[item.RowId] = new(
                            ReplacementKind.MountWhistle,
                            mount.Icon,
                            item.Icon);
                        break;
                    }
                    case UNLOCK_LINK_ITEM_ACTION_TYPE:
                    {
                        var unlockLink = (uint)action.Data[0];
                        if (unlockLink == 0)
                        {
                            break;
                        }

                        if (action.Data[1] == HAIRSTYLE_UNLOCK_LINK_GROUP &&
                            hairstyleFallbackIconByUnlockLink.TryGetValue(unlockLink, out var hairstyleIcon))
                        {
                            replacementsByItemID[item.RowId] = new(
                                ReplacementKind.Hairstyle,
                                hairstyleIcon,
                                item.Icon,
                                UnlockLink: unlockLink);
                            break;
                        }

                        if (emoteIconByUnlockLink.TryGetValue(unlockLink, out var emoteIcon) &&
                            emoteIcon != 0)
                        {
                            replacementsByItemID[item.RowId] = new(
                                ReplacementKind.EmoteBook,
                                emoteIcon,
                                item.Icon);
                        }

                        break;
                    }
                }
            }
        }

        public bool TryGetEnabledByItemID
        (
            uint                        itemID,
            RealItemIconConfig          config,
            out RealItemIconReplacement replacement
        )
        {
            if (itemID != 0 &&
                replacementsByItemID.TryGetValue(ItemUtil.GetBaseId(itemID).ItemId, out replacement) &&
                IsEnabled(replacement.Kind, config))
            {
                if (replacement.Kind == ReplacementKind.Hairstyle)
                {
                    replacement = replacement with
                    {
                        IconID = ResolveHairstyleIconID(replacement.UnlockLink, replacement.IconID)
                    };
                }

                return true;
            }

            replacement = default;
            return false;
        }

        public bool IsReplacementIcon
        (
            in RealItemIconReplacement replacement,
            uint                       iconID
        )
        {
            if (iconID == 0)
            {
                return false;
            }

            if (iconID == replacement.IconID)
            {
                return true;
            }

            return replacement.Kind == ReplacementKind.Hairstyle &&
                   hairstyleIconsByUnlockLink.TryGetValue(replacement.UnlockLink, out var icons) &&
                   icons.Contains(iconID);
        }

        public bool TryGetAnyByItemID
        (
            uint                        itemID,
            out RealItemIconReplacement replacement
        )
        {
            if (itemID != 0 &&
                replacementsByItemID.TryGetValue(ItemUtil.GetBaseId(itemID).ItemId, out replacement))
            {
                return true;
            }

            replacement = default;
            return false;
        }

        public bool TryGetByGlassesID
        (
            uint                        glassesID,
            out RealItemIconReplacement replacement
        ) =>
            replacementsByGlassesID.TryGetValue(glassesID, out replacement);

        public bool TryResolveShopIconID
        (
            uint               rawItemID,
            RealItemIconConfig config,
            out uint           iconID
        )
        {
            iconID = 0;
            if (rawItemID == 0)
            {
                return false;
            }

            if (TryGetEnabledByItemID(rawItemID, config, out var replacement))
            {
                iconID = replacement.IconID;
                return iconID != 0;
            }

            var (baseItemID, kind) = ItemUtil.GetBaseId(rawItemID);
            if (kind == ItemKind.EventItem || rawItemID >= EVENT_ITEM_ID_START)
            {
                if (LuminaGetter.TryGetRow<EventItem>(rawItemID, out var eventItem) && eventItem.Icon != 0)
                {
                    iconID = eventItem.Icon;
                    return true;
                }

                return false;
            }

            if (baseItemID == 0 ||
                !LuminaGetter.TryGetRow<Item>(baseItemID, out var item) ||
                item.Icon == 0)
            {
                return false;
            }

            iconID = item.Icon + (kind == ItemKind.Hq ? HQ_ICON_OFFSET : 0u);
            return true;
        }

        public void InvalidateUnlocks() => unlockedByGlassesID.Clear();

        public void PrepareUnlocks()
        {
            var frame = DalamudServices.Framework.LastUpdateUTC;
            var contentID = DalamudServices.PlayerState.ContentId;
            if (frame != unlockFrame || contentID != unlockContentID)
            {
                unlockedByGlassesID.Clear();
                unlockFrame     = frame;
                unlockContentID = contentID;
            }
        }

        public bool IsGlassesUnlocked(uint glassesID)
        {
            if (!unlockedByGlassesID.TryGetValue(glassesID, out var unlocked))
            {
                unlocked = glassesByID.TryGetValue(glassesID, out var glasses) &&
                           DalamudServices.UnlockState.IsGlassesUnlocked(glasses);
                unlockedByGlassesID.Add(glassesID, unlocked);
            }

            return unlocked;
        }

        private uint ResolveHairstyleIconID
        (
            uint unlockLink,
            uint fallbackIconID
        )
        {
            var player = GameControl.GetLocalPlayer();
            if (player == null)
            {
                return fallbackIconID;
            }

            ref readonly var customize = ref player->Character.DrawData.CustomizeData;
            return hairstyleIconsByTribeGender.TryGetValue((customize.Tribe, customize.Sex), out var tribeMap) &&
                   tribeMap.TryGetValue(unlockLink, out var matchedIcon)
                ? matchedIcon
                : fallbackIconID;
        }

        private static bool IsEnabled
        (
            ReplacementKind    kind,
            RealItemIconConfig config
        ) =>
            kind switch
            {
                ReplacementKind.FacewearGlasses => config.FacewearGlasses,
                ReplacementKind.Hairstyle => config.Hairstyles,
                ReplacementKind.MountWhistle => config.MountWhistles,
                ReplacementKind.EmoteBook => config.EmoteBooks,
                _ => false,
            };

        #region 常量

        private const uint GLASSES_ITEM_ACTION_TYPE     = 37_312;
        private const uint MOUNT_ITEM_ACTION_TYPE       = 1_322;
        private const uint UNLOCK_LINK_ITEM_ACTION_TYPE = 2_633;
        private const uint HAIRSTYLE_UNLOCK_LINK_GROUP  = 4_659;
        private const uint PLACEHOLDER_HAIRSTYLE_ICON   = 131_094;
        private const uint HQ_ICON_OFFSET               = 1_000_000;
        private const uint EVENT_ITEM_ID_START          = 2_000_000;

        #endregion
    }
}
