using System.Threading;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.Gui.FlyText;
using Dalamud.Game.Gui.NamePlate;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using InteropGenerator.Runtime;
using OmenTools;
using OmenTools.Extensions;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.PublicBridge;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class DisplayTextReplacement : OmniModuleBase
{
    private const string BANNER_PARTY_ADDON_NAME = "BannerParty";

    public override ModuleInfo Info { get; } = new()
    {
        Category                = ModuleCategory.Interface,
        Author                  = "YouShu",
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]                        = "Feature.DisplayTextReplacement.Title",
            ["Description"]                  = "Feature.DisplayTextReplacement.Description",
            ["Scope.GameUI"]                 = "Feature.DisplayTextReplacement.Scope.GameUI",
            ["Scope.GameInterfaceNodes"]     = "Feature.DisplayTextReplacement.Scope.GameInterfaceNodes",
            ["Scope.GameNamePlates"]         = "Feature.DisplayTextReplacement.Scope.GameNamePlates",
            ["Scope.GameChatLog"]            = "Feature.DisplayTextReplacement.Scope.GameChatLog",
            ["Scope.GameFlyText"]            = "Feature.DisplayTextReplacement.Scope.GameFlyText",
            ["Scope.GamePartyBanner"]        = "Feature.DisplayTextReplacement.Scope.GamePartyBanner",
            ["Scope.PluginUI"]               = "Feature.DisplayTextReplacement.Scope.PluginUI",
            ["Scope.PluginUI.Help"]          = "Feature.DisplayTextReplacement.Scope.PluginUI.Help",
            ["Scope.PluginUI.Unavailable"]   = "Feature.DisplayTextReplacement.Scope.PluginUI.Unavailable",
            ["Rule.SourceHint"]              = "Feature.DisplayTextReplacement.Rule.SourceHint",
            ["Rule.TargetHint"]              = "Feature.DisplayTextReplacement.Rule.TargetHint",
            ["Rule.Add"]                     = "Feature.DisplayTextReplacement.Rule.Add",
            ["Rule.Empty"]                   = "Feature.DisplayTextReplacement.Rule.Empty",
            ["Rule.InvalidRegex"]            = "Feature.DisplayTextReplacement.Rule.InvalidRegex",
            ["Column.Source"]                = "Feature.DisplayTextReplacement.Column.Source",
            ["Column.Target"]                = "Feature.DisplayTextReplacement.Column.Target",
            ["Column.Mode"]                  = "Feature.DisplayTextReplacement.Column.Mode",
            ["Column.Action"]                = "Common.Action",
            ["Mode.Contains"]                = "Feature.DisplayTextReplacement.Mode.Contains",
            ["Mode.Exact"]                   = "Feature.DisplayTextReplacement.Mode.Exact",
            ["Mode.Regex"]                   = "Feature.DisplayTextReplacement.Mode.Regex",
            ["Common.Delete"]                = "Common.Delete"
        });

    private readonly Settings       config;
    private readonly IFeatureAccess featureGate;

    private RuleSnapshot                          ruleSnapshot = RuleSnapshot.Empty;
    private Hook<AtkTextNode.Delegates.SetText>?  atkTextNodeSetTextHook;
    private AddonEventRegistry?                   addonEvents;
    private bool                                  namePlateSubscribed;
    private bool                                  chatSubscribed;
    private bool                                  flyTextSubscribed;
    private bool                                  bannerPartySubscribed;

    [ThreadStatic]
    private static int atkSetTextReentryDepth;

    [ThreadStatic]
    private static int panelSuppressionDepth;

    internal DisplayTextReplacement
    (
        Settings       config,
        Action         saveConfig,
        IFeatureAccess featureGate
    )
    {
        this.config      = config;
        this.featureGate = featureGate;

        if (NormalizeConfig(config))
        {
            saveConfig();
        }

        RebuildRuleSnapshot();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        using var suppression = BeginPanelSuppression();
        var       changed     = Panel.Draw(this, config);
        if (!changed)
        {
            return false;
        }

        RebuildRuleSnapshot();
        if (IsEnabled)
        {
            ApplyActiveRuntimeScopes();
        }

        return true;
    }

    public override bool ResetSettings()
    {
        if (config.ReplaceGameUI &&
            config.GameInterfaceNodes &&
            config.GameNamePlates &&
            config.GameChatLog &&
            config.GameFlyText &&
            config.GamePartyBanner &&
            config.ReplacePluginUI &&
            config.Rules.Count == 0)
        {
            return false;
        }

        config.ReplaceGameUI      = true;
        config.GameInterfaceNodes = true;
        config.GameNamePlates     = true;
        config.GameChatLog        = true;
        config.GameFlyText        = true;
        config.GamePartyBanner    = true;
        config.ReplacePluginUI    = true;
        config.Rules.Clear();

        RebuildRuleSnapshot();
        if (IsEnabled)
        {
            ApplyActiveRuntimeScopes();
        }

        return true;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        if (!featureGate.CanUsePrivateFeature(out var reason))
        {
            throw new InvalidOperationException(reason);
        }

        RebuildRuleSnapshot();

        atkTextNodeSetTextHook = DalamudServices.Hook.HookFromMemberFunction(
            typeof(AtkTextNode.MemberFunctionPointers),
            nameof(AtkTextNode.MemberFunctionPointers.SetText),
            (AtkTextNode.Delegates.SetText)OnAtkTextNodeSetText);
        activation.Add(atkTextNodeSetTextHook);
        activation.OnStopping(atkTextNodeSetTextHook.Disable);

        activation.OnStopping(DisableAllSubscriptions);

        InitializeImGuiHook(activation);
        ApplyActiveRuntimeScopes();
    }

    protected override void OnStop()
    {
        DisableAllSubscriptions();
        atkTextNodeSetTextHook = null;
        addonEvents            = null;
        CleanupImGuiHookState();
        RequestNamePlateRedrawSafe();
    }

    private bool IsGameInterfaceNodesActive =>
        IsEnabled &&
        !IsDisposing &&
        config.ReplaceGameUI &&
        config.GameInterfaceNodes;

    private bool IsGameNamePlatesActive =>
        IsEnabled &&
        !IsDisposing &&
        config.ReplaceGameUI &&
        config.GameNamePlates;

    private bool IsGameChatLogActive =>
        IsEnabled &&
        !IsDisposing &&
        config.ReplaceGameUI &&
        config.GameChatLog;

    private bool IsGameFlyTextActive =>
        IsEnabled &&
        !IsDisposing &&
        config.ReplaceGameUI &&
        config.GameFlyText;

    private bool IsGamePartyBannerActive =>
        IsEnabled &&
        !IsDisposing &&
        config.ReplaceGameUI &&
        config.GamePartyBanner;

    private bool IsPluginUIActive =>
        IsEnabled &&
        !IsDisposing &&
        config.ReplacePluginUI;

    private void RebuildRuleSnapshot() =>
        Volatile.Write(ref ruleSnapshot, RuleSnapshot.Build(config.Rules));

    private void ApplyActiveRuntimeScopes()
    {
        var wantInterfaceNodes = config.ReplaceGameUI && config.GameInterfaceNodes;
        if (atkTextNodeSetTextHook is not null)
        {
            if (wantInterfaceNodes)
                atkTextNodeSetTextHook.Enable();
            else
                atkTextNodeSetTextHook.Disable();
        }

        var wantNamePlates = config.ReplaceGameUI && config.GameNamePlates;
        if (wantNamePlates != namePlateSubscribed)
        {
            if (wantNamePlates)
            {
                DService.Instance().NamePlate.OnNamePlateUpdate += OnNamePlateUpdate;
                namePlateSubscribed                              = true;
            }
            else
            {
                DService.Instance().NamePlate.OnNamePlateUpdate -= OnNamePlateUpdate;
                namePlateSubscribed                              = false;
            }
        }

        RequestNamePlateRedrawSafe();

        var wantChat = config.ReplaceGameUI && config.GameChatLog;
        if (wantChat != chatSubscribed)
        {
            if (wantChat)
            {
                DalamudServices.ChatGUI.CheckMessageHandled += OnChatCheckMessageHandled;
                chatSubscribed                               = true;
            }
            else
            {
                DalamudServices.ChatGUI.CheckMessageHandled -= OnChatCheckMessageHandled;
                chatSubscribed                               = false;
            }
        }

        var wantFlyText = config.ReplaceGameUI && config.GameFlyText;
        if (wantFlyText != flyTextSubscribed)
        {
            if (wantFlyText)
            {
                DalamudServices.FlyText.FlyTextCreated += OnFlyTextCreated;
                flyTextSubscribed                       = true;
            }
            else
            {
                DalamudServices.FlyText.FlyTextCreated -= OnFlyTextCreated;
                flyTextSubscribed                       = false;
            }
        }

        var wantBannerParty = config.ReplaceGameUI && config.GamePartyBanner;
        if (wantBannerParty != bannerPartySubscribed)
        {
            if (wantBannerParty)
            {
                addonEvents ??= new AddonEventRegistry(DalamudServices.AddonLifecycle);
                addonEvents.Register(AddonEvent.PreSetup,    BANNER_PARTY_ADDON_NAME, OnBannerPartyPreSetup);
                addonEvents.Register(AddonEvent.PostSetup,   BANNER_PARTY_ADDON_NAME, OnBannerPartyPostRender);
                addonEvents.Register(AddonEvent.PostRefresh, BANNER_PARTY_ADDON_NAME, OnBannerPartyPostRender);
                bannerPartySubscribed = true;
            }
            else
            {
                addonEvents?.Dispose();
                addonEvents           = null;
                bannerPartySubscribed = false;
            }
        }

        UpdateImGuiHookEnabled(config.ReplacePluginUI);
    }

    private void DisableAllSubscriptions()
    {
        if (namePlateSubscribed)
        {
            DService.Instance().NamePlate.OnNamePlateUpdate -= OnNamePlateUpdate;
            namePlateSubscribed                              = false;
        }

        if (chatSubscribed)
        {
            DalamudServices.ChatGUI.CheckMessageHandled -= OnChatCheckMessageHandled;
            chatSubscribed                               = false;
        }

        if (flyTextSubscribed)
        {
            DalamudServices.FlyText.FlyTextCreated -= OnFlyTextCreated;
            flyTextSubscribed                       = false;
        }

        if (bannerPartySubscribed)
        {
            addonEvents?.Dispose();
            bannerPartySubscribed = false;
        }

        UpdateImGuiHookEnabled(false);
    }

    private static void RequestNamePlateRedrawSafe()
    {
        try
        {
            DService.Instance().NamePlate.RequestRedraw();
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Debug(ex, "[DisplayTextReplacement] RequestNamePlateRedraw failed.");
        }
    }

    private void OnAtkTextNodeSetText
    (
        AtkTextNode*   textNode,
        CStringPointer text
    )
    {
        var hook = atkTextNodeSetTextHook;
        if (hook is null)
        {
            return;
        }

        if (textNode == null ||
            !text.HasValue ||
            atkSetTextReentryDepth > 0 ||
            !IsGameInterfaceNodesActive)
        {
            hook.Original(textNode, text);
            return;
        }

        var snapshot = Volatile.Read(ref ruleSnapshot);
        if (!snapshot.HasActiveRules)
        {
            hook.Original(textNode, text);
            return;
        }

        var rawBytes = text.AsSpan();
        if (rawBytes.IsEmpty || !snapshot.TryReplaceSeStringBytes(rawBytes, out var encodedNullTerminated))
        {
            hook.Original(textNode, text);
            return;
        }

        atkSetTextReentryDepth++;
        try
        {
            fixed (byte* replacedPtr = encodedNullTerminated)
            {
                hook.Original(textNode, new CStringPointer(replacedPtr));
            }

            // AtkTextNode.SetText caches the caller pointer in OriginalTextPointer for later ApplyTextFlow passes.
            textNode->OriginalTextPointer = textNode->NodeText.StringPtr;
        }
        finally
        {
            atkSetTextReentryDepth--;
        }
    }

    private void OnNamePlateUpdate
    (
        INamePlateUpdateContext                  context,
        IReadOnlyList<INamePlateUpdateHandler> handlers
    )
    {
        if (!IsGameNamePlatesActive)
        {
            return;
        }

        var snapshot = Volatile.Read(ref ruleSnapshot);
        if (!snapshot.HasActiveRules)
        {
            return;
        }

        for (var i = 0; i < handlers.Count; i++)
        {
            var handler = handlers[i];
            if (handler.Name is { Payloads.Count: > 0 } name &&
                snapshot.TryReplaceSeString(name, out var replacedName))
            {
                handler.Name = replacedName;
            }

            if (handler.Title is { Payloads.Count: > 0 } title &&
                snapshot.TryReplaceSeString(title, out var replacedTitle))
            {
                handler.Title = replacedTitle;
            }

            if (handler.FreeCompanyTag is { Payloads.Count: > 0 } fcTag &&
                snapshot.TryReplaceSeString(fcTag, out var replacedFcTag))
            {
                handler.FreeCompanyTag = replacedFcTag;
            }
        }
    }

    private void OnChatCheckMessageHandled(IHandleableChatMessage message)
    {
        if (!IsGameChatLogActive || message.IsHandled)
        {
            return;
        }

        var snapshot = Volatile.Read(ref ruleSnapshot);
        if (!snapshot.HasActiveRules)
        {
            return;
        }

        if (message.Sender is { Payloads.Count: > 0 } sender &&
            snapshot.TryReplaceSeString(sender, out var replacedSender))
        {
            message.Sender = replacedSender;
        }

        if (message.Message is { Payloads.Count: > 0 } body &&
            snapshot.TryReplaceSeString(body, out var replacedBody))
        {
            message.Message = replacedBody;
        }
    }

    private void OnFlyTextCreated
    (
        ref FlyTextKind kind,
        ref int         val1,
        ref int         val2,
        ref SeString    text1,
        ref SeString    text2,
        ref uint        color,
        ref uint        icon,
        ref uint        damageTypeIcon,
        ref float       yOffset,
        ref bool        handled
    )
    {
        if (handled || !IsGameFlyTextActive)
        {
            return;
        }

        var snapshot = Volatile.Read(ref ruleSnapshot);
        if (!snapshot.HasActiveRules)
        {
            return;
        }

        if (text1 is { Payloads.Count: > 0 } &&
            snapshot.TryReplaceSeString(text1, out var replacedText1))
        {
            text1 = replacedText1;
        }

        if (text2 is { Payloads.Count: > 0 } &&
            snapshot.TryReplaceSeString(text2, out var replacedText2))
        {
            text2 = replacedText2;
        }
    }

    private void OnBannerPartyPreSetup(AddonEvent type, AddonArgs args)
    {
        if (!IsGamePartyBannerActive)
        {
            return;
        }

        var snapshot = Volatile.Read(ref ruleSnapshot);
        if (!snapshot.HasActiveRules)
        {
            return;
        }

        var agentModule = AgentModule.Instance();
        if (agentModule == null)
        {
            return;
        }

        var bannerAgent = (AgentBannerInterface*)agentModule->GetAgentByInternalId(AgentId.BannerParty);
        if (bannerAgent == null || bannerAgent->Data == null)
        {
            return;
        }

        var characters = bannerAgent->Data->Characters;
        for (var i = 0; i < characters.Length; i++)
        {
            ref var character = ref characters[i];
            ReplaceBannerCharacterNames(ref character, snapshot);
            ReplaceUtf8StringInPlace(ref character.Title, snapshot);
        }
    }

    private void OnBannerPartyPostRender(AddonEvent type, AddonArgs args)
    {
        if (!IsGamePartyBannerActive)
        {
            return;
        }

        var snapshot = Volatile.Read(ref ruleSnapshot);
        if (!snapshot.HasActiveRules)
        {
            return;
        }

        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null || addon->UldManager.NodeList == null)
        {
            return;
        }

        var nodeCount = addon->UldManager.NodeListCount;
        var nodeList  = addon->UldManager.NodeList;
        for (var i = 0; i < nodeCount; i++)
        {
            var node = nodeList[i];
            if (node == null || node->Type != NodeType.Text)
            {
                continue;
            }

            var textNode = (AtkTextNode*)node;
            var rawBytes = textNode->NodeText.AsSpan();
            if (rawBytes.IsEmpty || !snapshot.TryReplaceSeStringBytes(rawBytes, out var encodedNullTerminated))
            {
                continue;
            }

            atkSetTextReentryDepth++;
            try
            {
                textNode->SetText(encodedNullTerminated);
            }
            finally
            {
                atkSetTextReentryDepth--;
            }
        }
    }

    private static void ReplaceBannerCharacterNames
    (
        ref AgentBannerInterface.Storage.CharacterData character,
        RuleSnapshot                                   snapshot
    )
    {
        var name1 = ReadUtf8StringText(ref character.Name1);
        var name2 = ReadUtf8StringText(ref character.Name2);

        if (name1.Length > 0 && name2.Length > 0)
        {
            var fullName = $"{name1} {name2}";
            if (snapshot.TryReplacePlainText(fullName, out var replacedFull))
            {
                WriteUtf8StringText(ref character.Name1, replacedFull);
                WriteUtf8StringText(ref character.Name2, string.Empty);
                return;
            }
        }

        if (name1.Length > 0 && snapshot.TryReplacePlainText(name1, out var replacedName1))
        {
            WriteUtf8StringText(ref character.Name1, replacedName1);
        }

        if (name2.Length > 0 && snapshot.TryReplacePlainText(name2, out var replacedName2))
        {
            WriteUtf8StringText(ref character.Name2, replacedName2);
        }
    }

    private static void ReplaceUtf8StringInPlace
    (
        ref Utf8String value,
        RuleSnapshot   snapshot
    )
    {
        var text = ReadUtf8StringText(ref value);
        if (text.Length > 0 && snapshot.TryReplacePlainText(text, out var replaced))
        {
            WriteUtf8StringText(ref value, replaced);
        }
    }

    private static string ReadUtf8StringText(ref Utf8String value)
    {
        var bytes = value.AsSpan();
        return bytes.IsEmpty ? string.Empty : System.Text.Encoding.UTF8.GetString(bytes);
    }

    private static void WriteUtf8StringText(ref Utf8String target, string value)
    {
        var byteCount = System.Text.Encoding.UTF8.GetByteCount(value);
        var buffer    = new byte[byteCount + 1];
        System.Text.Encoding.UTF8.GetBytes(value, buffer);
        buffer[byteCount] = 0;
        fixed (byte* ptr = buffer)
        {
            target.SetString(new CStringPointer(ptr));
        }
    }

    private static PanelSuppressionScope BeginPanelSuppression()
    {
        panelSuppressionDepth++;
        return new PanelSuppressionScope();
    }

    private readonly ref struct PanelSuppressionScope
    {
        public void Dispose() => panelSuppressionDepth--;
    }

    private static bool NormalizeConfig(Settings config)
    {
        var changed = false;
        if (config.Rules is null)
        {
            config.Rules = [];
            changed      = true;
        }

        for (var i = config.Rules.Count - 1; i >= 0; i--)
        {
            var rule = config.Rules[i];
            if (rule is null)
            {
                config.Rules.RemoveAt(i);
                changed = true;
                continue;
            }

            if (rule.Source is null)
            {
                rule.Source = string.Empty;
                changed     = true;
            }

            if (rule.Target is null)
            {
                rule.Target = string.Empty;
                changed     = true;
            }

            if (!Enum.IsDefined(rule.MatchMode))
            {
                rule.MatchMode = TextMatchMode.Contains;
                changed        = true;
            }
        }

        return changed;
    }

    public sealed class Settings
    {
        public bool ReplaceGameUI { get; set; } = true;

        public bool GameInterfaceNodes { get; set; } = true;

        public bool GameNamePlates { get; set; } = true;

        public bool GameChatLog { get; set; } = true;

        public bool GameFlyText { get; set; } = true;

        public bool GamePartyBanner { get; set; } = true;

        public bool ReplacePluginUI { get; set; } = true;

        public List<ReplacementRule> Rules { get; set; } = [];
    }

    public enum TextMatchMode
    {
        Contains = 0,
        Exact    = 1,
        Regex    = 2
    }

    public sealed class ReplacementRule
    {
        public bool Enabled { get; set; } = true;

        public string Source { get; set; } = string.Empty;

        public string Target { get; set; } = string.Empty;

        public TextMatchMode MatchMode { get; set; } = TextMatchMode.Contains;
    }
}
