using System.Diagnostics.CodeAnalysis;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.BaseTypes;
using AddonToolkit.Nodes;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmniToolbox.NativeUI;

namespace OmniToolbox.TreePublic;

public sealed partial class DesynthesisEnhancement
{
    internal sealed class DesynthesisEnhancementWindow : NativeAddon
    {
        private readonly DesynthesisEnhancementConfig config;
        private readonly Action                       saveConfig;
        private readonly Action                       onExclusionChanged;
        private readonly Action                       toggleBatch;
        private readonly Func<bool>                   isRunning;
        private ButtonNode?                           startButton;
        private bool                                  displayedRunning;

        [SetsRequiredMembers]
        public DesynthesisEnhancementWindow
        (
            DesynthesisEnhancementConfig config,
            Action                       saveConfig,
            Action                       onExclusionChanged,
            Action                       toggleBatch,
            Func<bool>                   isRunning
        )
        {
            this.config             = config;
            this.saveConfig         = saveConfig;
            this.onExclusionChanged = onExclusionChanged;
            this.toggleBatch        = toggleBatch;
            this.isRunning          = isRunning;
            InternalName            = "OmniDesynthesisEnhancement";
            Title                   = OmniLoc.Get("DesynthesisEnhancementTitle");
            Subtitle                = string.Empty;
            Size                    = new(380f, 150f);
            ContentPadding          = new(8f, 4f);
            Style                   = OmniUIStyles.Standard;
            RememberClosePosition   = false;
            RespectCloseAll         = false;
            DisableClose            = true;
            EnableContextMenu       = false;
        }

        protected override unsafe void OnSetup
        (
            AtkUnitBase*   addon,
            Span<AtkValue> atkValueSpan
        )
        {
            if (DalamudServices.IsUnloading)
                return;

            if (WindowNode is not null)
                WindowNode.ShowCloseButton = false;

            const float CHECKBOX_GAP = 12f;
            var skipHQ = CreateCheckbox("Feature.DesynthesisEnhancement.SkipHQ", config.SkipHQ, value =>
            {
                config.SkipHQ = value;
                onExclusionChanged();
            });
            var confirm = CreateCheckbox("Feature.DesynthesisEnhancement.ConfirmWhenManual", config.ConfirmWhenManual,
                value => config.ConfirmWhenManual = value);
            var excludeProtected = CreateCheckbox("Feature.AutoGCSeal.ExcludeProtected", config.SkipExcludedItems, value =>
            {
                config.SkipExcludedItems = value;
                onExclusionChanged();
            });
            excludeProtected.TextTooltip = new SeStringBuilder()
                .AddIcon(BitmapFontIcon.ExclamationRectangle)
                .AddText($" {OmniLoc.Get("Feature.AutoGCSeal.ExcludeProtected.Help")}")
                .Build()
                .Encode();
            var normalQuality = CreateCheckbox("Feature.DesynthesisEnhancement.GuaranteeNQ", config.GuaranteeNQ,
                value => config.GuaranteeNQ = value);

            var firstRowWidth = skipHQ.Width + CHECKBOX_GAP + confirm.Width + CHECKBOX_GAP + excludeProtected.Width;
            var width = MathF.Ceiling(MathF.Max(firstRowWidth, normalQuality.Width));
            var position = ContentStartPosition;
            skipHQ.Position           = position;
            confirm.Position          = position + new Vector2(skipHQ.Width + CHECKBOX_GAP, 0f);
            excludeProtected.Position = position + new Vector2(skipHQ.Width + CHECKBOX_GAP + confirm.Width + CHECKBOX_GAP, 0f);
            normalQuality.Position    = position + new Vector2(0f, 32f);
            displayedRunning          = isRunning();
            startButton               = new()
            {
                Position = position + new Vector2(0f, 64f),
                Size = new(width, 28f),
                String = OmniLoc.Get(displayedRunning ? "Feature.DesynthesisEnhancement.Stop" : "Feature.DesynthesisEnhancement.Start"),
                OnClick = toggleBatch
            };
            startButton.AttachNode(this);
            SetWindowSize(Size + new Vector2(width - ContentSize.X, 96f - ContentSize.Y));
            if (AddonHelper.TryGetByName("SalvageItemSelector", out var selector) && selector->IsAddonAndNodesReady())
                SyncPosition(selector);
        }

        protected override unsafe void OnDraw(AtkUnitBase* addon)
        {
            if (DalamudServices.IsUnloading)
                return;

            if (!AddonHelper.TryGetByName("SalvageItemSelector", out var selector) ||
                !selector->IsAddonAndNodesReady() || !selector->IsVisible)
            {
                Close();
                return;
            }

            SyncPosition(selector);
            var running = isRunning();
            if (startButton is not null && displayedRunning != running)
            {
                displayedRunning   = running;
                startButton.String = OmniLoc.Get(running ? "Feature.DesynthesisEnhancement.Stop" : "Feature.DesynthesisEnhancement.Start");
            }
        }

        protected override unsafe void OnFinalize(AtkUnitBase* addon) => startButton = null;

        internal unsafe void SyncPosition(AtkUnitBase* selector)
        {
            if (!DalamudServices.IsUnloading && InternalAddon != null)
                OmniNativeWindowAttachment.SyncBeside(this, InternalAddon, selector, 6f, 0f, preferRight: true);
        }

        private CheckboxNode CreateCheckbox
        (
            string       key,
            bool         isChecked,
            Action<bool> onChanged
        )
        {
            var text = OmniLoc.Get(key);
            var checkbox = new CheckboxNode
            {
                Height = 24f,
                String = text,
                IsChecked = isChecked
            };
            checkbox.OnClick = value =>
            {
                onChanged(value);
                saveConfig();
            };
            checkbox.Width = MathF.Ceiling(checkbox.Height + checkbox.Label.GetTextDrawSize(text).X + 4f);
            checkbox.AttachNode(this);
            return checkbox;
        }
    }
}
