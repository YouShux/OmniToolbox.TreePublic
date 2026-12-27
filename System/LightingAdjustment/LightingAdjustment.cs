using Dalamud.Plugin.Services;
using Lumina.Data;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed partial class LightingAdjustment(LightingAdjustment.Settings config) : OmniModuleBase
{
    internal readonly record struct PresetDefinition
    (
        string Key,
        float  GlareIntensity,
        float  GlareThreshold,
        float  ExposureEv,
        float  HighlightSuppression
    );

    internal static readonly PresetDefinition[] Presets =
    [
        new("Preset.Soft", 0.55f, 1.25f, 0.00f, 0.50f),
        new("Preset.NoGlare", 0.00f, 1.00f, 0.00f, 0.45f),
        new("Preset.AntiOverexposure", 0.30f, 1.60f, -0.15f, 0.70f),
        new("Preset.Vanilla", 1.00f, 1.00f, 0.00f, 0.00f)
    ];

    private readonly Settings config = Prepare(config);
    private LightingShaderReplacer? replacer;
    private bool updateSubscribed;
    private long nextHookRetryTick;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "LightingAdjustmentTitle",
            ["Description"] = "LightingAdjustmentDescription",
            ["Presets"] = "Feature.LightingAdjustment.Presets",
            ["Preset.Soft"] = "Feature.LightingAdjustment.Preset.Soft",
            ["Preset.NoGlare"] = "Feature.LightingAdjustment.Preset.NoGlare",
            ["Preset.AntiOverexposure"] = "Feature.LightingAdjustment.Preset.AntiOverexposure",
            ["Preset.Vanilla"] = "Feature.LightingAdjustment.Preset.Vanilla",
            ["HoldOriginal"] = "Feature.LightingAdjustment.HoldOriginal",
            ["HoldOriginal.Help"] = "Feature.LightingAdjustment.HoldOriginal.Help",
            ["GlareIntensity"] = "Feature.LightingAdjustment.GlareIntensity",
            ["GlareIntensity.Help"] = "Feature.LightingAdjustment.GlareIntensity.Help",
            ["GlareThreshold"] = "Feature.LightingAdjustment.GlareThreshold",
            ["GlareThreshold.Help"] = "Feature.LightingAdjustment.GlareThreshold.Help",
            ["Exposure"] = "Feature.LightingAdjustment.Exposure",
            ["Exposure.Help"] = "Feature.LightingAdjustment.Exposure.Help",
            ["HighlightSuppression"] = "Feature.LightingAdjustment.HighlightSuppression",
            ["HighlightSuppression.Help"] = "Feature.LightingAdjustment.HighlightSuppression.Help",
            ["Status.HookRetrying"] = "Feature.LightingAdjustment.Status.HookRetrying",
            ["Status.GlareUnavailable"] = "Feature.LightingAdjustment.Status.GlareUnavailable",
            ["Status.ToneMapUnavailable"] = "Feature.LightingAdjustment.Status.ToneMapUnavailable"
        });

    public override bool HasSettings => true;

    public override bool DrawSettings() => Panel.Draw(this, config);

    public override bool ResetSettings()
    {
        if (config.MatchesPreset(Presets[0]))
            return false;

        config.ApplyPreset(Presets[0]);
        PushParams();
        return true;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        var instance = new LightingShaderReplacer(
            ReadGameFile(Shaders.TONE_MAPPING_PATH),
            ReadGameFile(Shaders.BRIGHT_PASS_UPDATE_PATH),
            ReadGameFile(Shaders.BRIGHT_PASS_LEGACY_PATH),
            ShaderParams.From(config));

        replacer          = instance;
        nextHookRetryTick = 0;
        activation.Add(() =>
        {
            instance.Dispose();
            if (ReferenceEquals(replacer, instance))
                replacer = null;
        });

        activation.OnStopping(UnsubscribeUpdate);
        if (instance.HookState == ReplacerHookState.Retrying || instance.Bypass)
            EnsureUpdateSubscribed();
    }

    protected override void OnStop()
    {
        UnsubscribeUpdate();
        replacer = null;
    }

    internal void EnsureUpdateSubscribed()
    {
        if (updateSubscribed || !IsEnabled || Activation.IsStopping)
            return;

        DalamudServices.Framework.Update += OnFrameworkUpdate;
        updateSubscribed                  = true;
    }

    private void UnsubscribeUpdate()
    {
        if (!updateSubscribed)
            return;

        DalamudServices.Framework.Update -= OnFrameworkUpdate;
        updateSubscribed                  = false;
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (replacer is not { } active)
        {
            UnsubscribeUpdate();
            return;
        }

        if (active.Bypass && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            active.Bypass = false;

        if (active.HookState == ReplacerHookState.Retrying)
        {
            var now = Environment.TickCount64;
            if (now >= nextHookRetryTick)
            {
                nextHookRetryTick = now + 500;
                active.RetryHook();
            }
        }

        if (active.HookState != ReplacerHookState.Retrying && !active.Bypass)
            UnsubscribeUpdate();
    }

    private void PushParams()
    {
        replacer?.SetParams(ShaderParams.From(config));
    }

    private static byte[]? ReadGameFile(string path)
    {
        try
        {
            return DalamudServices.DataManager.GetFile<FileResource>(path)?.Data;
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Warning(ex, "[LightingAdjustment] Failed to read game file: {Path}", path);
            return null;
        }
    }

    private static Settings Prepare(Settings value)
    {
        value.Normalize();
        return value;
    }

    public sealed class Settings
    {
        public float GlareIntensity       = 0.55f;
        public float GlareThreshold       = 1.25f;
        public float ExposureEv;
        public float HighlightSuppression = 0.50f;

        internal bool MatchesPreset(in PresetDefinition preset) =>
            MathF.Abs(GlareIntensity - preset.GlareIntensity) < 0.005f &&
            MathF.Abs(GlareThreshold - preset.GlareThreshold) < 0.005f &&
            MathF.Abs(ExposureEv - preset.ExposureEv) < 0.005f &&
            MathF.Abs(HighlightSuppression - preset.HighlightSuppression) < 0.005f;

        internal void ApplyPreset(in PresetDefinition preset)
        {
            GlareIntensity       = preset.GlareIntensity;
            GlareThreshold       = preset.GlareThreshold;
            ExposureEv           = preset.ExposureEv;
            HighlightSuppression = preset.HighlightSuppression;
        }

        public void Normalize()
        {
            GlareIntensity       = ClampFinite(GlareIntensity, 0f, 1.5f, 0.55f);
            GlareThreshold       = ClampFinite(GlareThreshold, 0.5f, 4.0f, 1.25f);
            ExposureEv           = ClampFinite(ExposureEv, -2.0f, 1.0f, 0f);
            HighlightSuppression = ClampFinite(HighlightSuppression, 0f, 1.0f, 0.50f);
        }

        private static float ClampFinite(float value, float min, float max, float fallback) =>
            float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
    }
}
