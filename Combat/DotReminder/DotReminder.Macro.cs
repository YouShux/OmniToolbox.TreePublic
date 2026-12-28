using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using OmenTools.Interop.Game.Lumina;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaTextCommand = Lumina.Excel.Sheets.TextCommand;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class DotReminder
{
    private readonly Dictionary<uint, uint[]> macroActionCache = [];
    private          Dictionary<string, uint[]>? actionNameToIDs;
    private          string[]?                   actionCommandPrefixes;

    private void OnPrepareSlotForRender
    (
        RaptureHotbarModule*                      thisPtr,
        RaptureHotbarModule.HotbarSlot*           slot,
        RaptureHotbarModule.HotbarUIIntermediate* intermediate
    )
    {
        PrepareSlotForRenderHook!.Original(thisPtr, slot, intermediate);

        try
        {
            if (!config.HighlightHotbarAction ||
                highlightedActions.Count == 0 ||
                slot == null ||
                intermediate == null ||
                intermediate->DrawAnts ||
                slot->CommandType != RaptureHotbarModule.HotbarSlotType.Macro)
            {
                return;
            }

            if (ShouldHighlightMacroSlot(slot->CommandId))
            {
                intermediate->DrawAnts = true;
            }
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Error(ex, "DotReminder PrepareSlotForRender failed.");
        }
    }

    private void OnMacroSavePending
    (
        RaptureMacroModule* thisPtr,
        bool                needsSave,
        uint                set
    )
    {
        MacroSavePendingHook!.Original(thisPtr, needsSave, set);
        if (needsSave)
        {
            macroActionCache.Clear();
        }
    }

    private bool ShouldHighlightMacroSlot(uint commandID)
    {
        var actionIDs = GetOrParseMacroActionIDs(commandID);
        if (actionIDs.Length == 0)
        {
            return false;
        }

        var actionManager = ActionManager.Instance();
        for (var index = 0; index < actionIDs.Length; index++)
        {
            var actionID = actionIDs[index];
            if (highlightedActions.Contains(actionID))
            {
                return true;
            }

            if (actionManager != null)
            {
                var adjusted = actionManager->GetAdjustedActionId(actionID);
                if (adjusted != 0 && highlightedActions.Contains(adjusted))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private uint[] GetOrParseMacroActionIDs(uint commandID)
    {
        if (macroActionCache.TryGetValue(commandID, out var cached))
        {
            return cached;
        }

        var parsed = ParseMacroActionIDs(commandID);
        if (macroActionCache.Count >= MAX_CACHED_MACROS)
        {
            macroActionCache.Clear();
        }

        macroActionCache[commandID] = parsed;
        return parsed;
    }

    private uint[] ParseMacroActionIDs(uint commandID)
    {
        // HotbarSlot.CommandId 对宏槽固定编码为高字节 set（0=个人、1=共用）、低字节 index（0..99）。
        var set = commandID >> 8;
        var index = commandID & 0xFFu;
        if (set >= MACRO_SET_COUNT || index >= MACROS_PER_SET)
        {
            return [];
        }

        var macroModule = RaptureMacroModule.Instance();
        var macro = macroModule == null ? null : macroModule->GetMacro(set, index);
        if (macro == null || !macro->IsNotEmpty())
        {
            return [];
        }

        var prefixes = GetOrBuildActionCommandPrefixes();
        var nameMap = GetOrBuildActionNameMap();
        List<uint>? resolved = null;

        for (var lineIndex = 0; lineIndex < MACRO_LINE_COUNT; lineIndex++)
        {
            var rawPtr = macro->Lines[lineIndex].StringPtr;
            if (!rawPtr.HasValue || *rawPtr.Value == 0)
            {
                continue;
            }

            var line = ReadDecodedMacroLine((nint)rawPtr.Value);
            if (!TryParseMacroActionName(line, prefixes, out var actionName) ||
                !nameMap.TryGetValue(actionName, out var candidateIDs))
            {
                continue;
            }

            resolved ??= new List<uint>(4);
            for (var candidateIndex = 0; candidateIndex < candidateIDs.Length; candidateIndex++)
            {
                var candidateID = candidateIDs[candidateIndex];
                if (!resolved.Contains(candidateID))
                {
                    resolved.Add(candidateID);
                }
            }
        }

        return resolved is null ? [] : resolved.ToArray();
    }

    private Dictionary<string, uint[]> GetOrBuildActionNameMap()
    {
        if (actionNameToIDs is not null)
        {
            return actionNameToIDs;
        }

        var grouped = new Dictionary<string, List<uint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in LuminaGetter.Get<LuminaAction>())
        {
            // 仅收录非 PvP 且归属职业分类的技能，既排除同名的怪物技能，又保留均衡注药/彼岸花等变身技能。
            if (row.IsPvP || row.ClassJobCategory.RowId == 0 || row.Name.IsEmpty)
            {
                continue;
            }

            var name = row.Name.ToString().Trim();
            if (name.Length == 0)
            {
                continue;
            }

            if (!grouped.TryGetValue(name, out var list))
            {
                list          = new List<uint>(2);
                grouped[name] = list;
            }

            list.Add(row.RowId);
        }

        var map = new Dictionary<string, uint[]>(grouped.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, list) in grouped)
        {
            map[name] = list.ToArray();
        }

        actionNameToIDs = map;
        return map;
    }

    private string[] GetOrBuildActionCommandPrefixes()
    {
        if (actionCommandPrefixes is not null)
        {
            return actionCommandPrefixes;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "/ac",
            "/action",
            "/blueaction"
        };
        AddTextCommandAliases(set, TEXT_COMMAND_ACTION_ROW_ID);
        AddTextCommandAliases(set, TEXT_COMMAND_BLUE_ACTION_ROW_ID);

        var ordered = set.ToArray();
        Array.Sort(ordered, static (left, right) => right.Length.CompareTo(left.Length));
        actionCommandPrefixes = ordered;
        return ordered;
    }

    private static void AddTextCommandAliases
    (
        HashSet<string> target,
        uint            rowID
    )
    {
        if (!LuminaGetter.TryGetRow<LuminaTextCommand>(rowID, out var row))
        {
            return;
        }

        AddIfCommand(target, row.Command.ToString());
        AddIfCommand(target, row.Alias.ToString());
        AddIfCommand(target, row.ShortCommand.ToString());
        AddIfCommand(target, row.ShortAlias.ToString());
    }

    private static void AddIfCommand
    (
        HashSet<string> target,
        string          value
    )
    {
        var trimmed = value.Trim();
        if (trimmed.Length > 1 && trimmed[0] == '/')
        {
            target.Add(trimmed);
        }
    }

    private static string ReadDecodedMacroLine(nint pointer)
    {
        var text = MemoryHelper.ReadSeStringNullTerminated(pointer).TextValue;
        if (text.Length == 0 || (text.IndexOf(AUTO_TRANSLATE_START) < 0 && text.IndexOf(AUTO_TRANSLATE_END) < 0))
        {
            return text;
        }

        return text.Replace(AUTO_TRANSLATE_START_STR, string.Empty, StringComparison.Ordinal)
            .Replace(AUTO_TRANSLATE_END_STR, string.Empty, StringComparison.Ordinal);
    }

    internal static bool TryParseMacroActionName
    (
        ReadOnlySpan<char>   line,
        ReadOnlySpan<string> commandPrefixes,
        out string           actionName
    )
    {
        actionName = string.Empty;
        line       = line.Trim();
        if (line.IsEmpty || line[0] != '/')
        {
            return false;
        }

        var matched = false;
        for (var index = 0; index < commandPrefixes.Length; index++)
        {
            var prefix = commandPrefixes[index].AsSpan();
            if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.Length > prefix.Length && !char.IsWhiteSpace(line[prefix.Length]))
            {
                continue;
            }

            line    = line[prefix.Length..].TrimStart();
            matched = true;
            break;
        }

        if (!matched || line.IsEmpty)
        {
            return false;
        }

        if (line[0] is '"' or '\u201c' or '\u201d')
        {
            var closingQuote = line[0] == '\u201c' ? '\u201d' : line[0];
            var closeIndex = line[1..].IndexOf(closingQuote);
            if (closeIndex <= 0)
            {
                return false;
            }

            var quoted = line.Slice(1, closeIndex).Trim();
            if (quoted.IsEmpty)
            {
                return false;
            }

            actionName = quoted.ToString();
            return true;
        }

        var placeholderIndex = line.IndexOf('<');
        var rawName = (placeholderIndex >= 0 ? line[..placeholderIndex] : line).Trim();
        if (rawName.IsEmpty)
        {
            return false;
        }

        actionName = rawName.ToString();
        return true;
    }

    private void ClearMacroCaches(bool releaseLookupTables)
    {
        macroActionCache.Clear();
        if (releaseLookupTables)
        {
            actionNameToIDs       = null;
            actionCommandPrefixes = null;
        }
    }

    #region 常量

    private const uint   MACRO_SET_COUNT                 = 2;
    private const uint   MACROS_PER_SET                  = 100;
    private const int    MACRO_LINE_COUNT                = 15;
    private const int    MAX_CACHED_MACROS               = 200;
    private const uint   TEXT_COMMAND_ACTION_ROW_ID      = 251;
    private const uint   TEXT_COMMAND_BLUE_ACTION_ROW_ID = 279;
    private const char   AUTO_TRANSLATE_START            = '\uE040';
    private const char   AUTO_TRANSLATE_END              = '\uE041';
    private const string AUTO_TRANSLATE_START_STR        = "\uE040";
    private const string AUTO_TRANSLATE_END_STR          = "\uE041";

    #endregion
}
