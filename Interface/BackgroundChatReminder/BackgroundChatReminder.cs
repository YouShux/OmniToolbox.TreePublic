using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Plugin.Services;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class BackgroundChatReminder : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "BackgroundChatReminderTitle",
            ["Description"] = "BackgroundChatReminderDescription",
            ["Feature.BackgroundChatReminder.Party"] = "Feature.BackgroundChatReminder.Party",
            ["Feature.BackgroundChatReminder.Tell"] = "Feature.BackgroundChatReminder.Tell"
        });

    private readonly Settings config;
    private bool              subscribed;

    public BackgroundChatReminder(Settings config)
    {
        this.config = config;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        activation.OnStopping(DisableSubscription);
        UpdateSubscription();
    }

    protected override void OnStop() => DisableSubscription();

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = BackgroundChatReminderPanel.Draw(config);
        if (changed && IsEnabled)
        {
            UpdateSubscription();
        }

        return changed;
    }

    private void UpdateSubscription()
    {
        if (config.EnableFlashOnTell || config.EnableFlashOnParty)
        {
            EnableSubscription();
            return;
        }

        DisableSubscription();
    }

    private void EnableSubscription()
    {
        if (subscribed || Activation.IsStopping)
        {
            return;
        }

        DalamudServices.ChatGUI.ChatMessage += OnChatMessage;
        subscribed = true;
    }

    private void DisableSubscription()
    {
        if (!subscribed)
        {
            return;
        }

        DalamudServices.ChatGUI.ChatMessage -= OnChatMessage;
        subscribed = false;
    }

    private void OnChatMessage(IHandleableChatMessage message)
    {
        if (Activation.IsStopping || message.IsHandled || GameState.IsForeground)
        {
            return;
        }

        if (message.LogKind is XivChatType.TellIncoming && config.EnableFlashOnTell ||
            (message.LogKind is XivChatType.Party or XivChatType.CrossParty) && config.EnableFlashOnParty)
        {
            Win32Interop.FlashCurrentProcessTaskbar(uint.MaxValue);
        }
    }

    public sealed class Settings
    {
        public bool EnableFlashOnTell { get; set; } = true;

        public bool EnableFlashOnParty { get; set; } = true;
    }
}
