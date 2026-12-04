using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using OmenTools;
using OmenTools.Interop.Game.Helpers;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    private sealed unsafe class GameSettingsManager
    {
        public const string KEY_UPSCALE_TYPE = "GraphicsRezoUpscaleType";
        public const string KEY_FRAME_LIMIT  = "Fps";
        public const string KEY_RADIAL_BLUR  = "RadialBlur_DX11";

        private const uint VALUE_DLSS       = 1U;
        private const uint VALUE_LIMIT_NONE = 0U;
        private const uint VALUE_BLUR_OFF   = 0U;

        private static readonly string[] ManagedKeys = [KEY_UPSCALE_TYPE, KEY_FRAME_LIMIT, KEY_RADIAL_BLUR];

        private readonly Settings config;
        private readonly Action   saveConfig;
        private DateTime          nextTickUTC = DateTime.MinValue;

        public GameSettingsManager
        (
            Settings config,
            Action   saveConfig
        )
        {
            this.config     = config;
            this.saveConfig = saveConfig;
            config.SavedGameSettings ??= new(StringComparer.Ordinal);
        }

        public bool HasSavedBackups => config.SavedGameSettings.Count > 0;

        public void ForceNextTick() => nextTickUTC = DateTime.MinValue;

        public void Tick
        (
            DateTime              nowUTC,
            EffectiveProfile      profile,
            GPUDetectionResult    hardware,
            FramePacingController pacing
        )
        {
            if (nowUTC < nextTickUTC)
            {
                return;
            }

            nextTickUTC = nowUTC.AddSeconds(1d);
            if (!DalamudServices.ClientState.IsLoggedIn)
            {
                return;
            }

            var configAddon = AddonHelper.GetByName("ConfigSystem");
            if (configAddon != null && configAddon->IsVisible)
            {
                return;
            }

            var savedChanged = false;
            foreach (var key in ManagedKeys)
            {
                var current = TryReadSystemOption(key);
                if (!current.HasValue)
                {
                    continue;
                }

                var desired = ResolveDesiredValue(key, profile, hardware, pacing);
                if (desired.HasValue)
                {
                    if (current.Value == desired.Value)
                    {
                        continue;
                    }

                    var hadBackup = config.SavedGameSettings.ContainsKey(key);
                    if (TryWriteSystemOption(key, desired.Value) && !hadBackup)
                    {
                        config.SavedGameSettings[key] = current.Value;
                        savedChanged                  = true;
                    }
                }
                else if (config.SavedGameSettings.TryGetValue(key, out var backup))
                {
                    config.SavedGameSettings.Remove(key);
                    savedChanged = true;
                    if (current.Value != backup)
                    {
                        TryWriteSystemOption(key, backup);
                    }
                }
            }

            if (savedChanged)
            {
                saveConfig();
            }
        }

        public bool RestoreAll()
        {
            if (config.SavedGameSettings.Count == 0)
            {
                return false;
            }

            foreach (var key in ManagedKeys)
            {
                if (config.SavedGameSettings.TryGetValue(key, out var backup) &&
                    TryReadSystemOption(key) is { } current &&
                    current != backup)
                {
                    TryWriteSystemOption(key, backup);
                }
            }

            config.SavedGameSettings.Clear();
            saveConfig();
            return true;
        }

        private static uint? ResolveDesiredValue
        (
            string                key,
            EffectiveProfile      profile,
            GPUDetectionResult    hardware,
            FramePacingController pacing
        )
        {
            if (!profile.AutoGameSettings)
            {
                return null;
            }

            return key switch
            {
                KEY_UPSCALE_TYPE => profile.ManageUpscaling && hardware.IsNvidiaRTX && IsUpscaleMappingValid()
                    ? VALUE_DLSS
                    : null,
                KEY_FRAME_LIMIT => profile.ManageFrameLimit && pacing.ReflexAvailable && pacing.GetCurrentCap().Rendered > 0f
                    ? VALUE_LIMIT_NONE
                    : null,
                KEY_RADIAL_BLUR => profile.ManageRadialBlur
                    ? VALUE_BLUR_OFF
                    : null,
                _ => null
            };
        }

        private static bool IsUpscaleMappingValid()
        {
            var cfgValue = TryReadSystemOption(KEY_UPSCALE_TYPE);
            if (cfgValue is not (0U or 1U))
            {
                return false;
            }

            var graphics = GraphicsConfig.Instance();
            return graphics == null || graphics->GraphicsRezoUpscaleType == cfgValue.Value + 1U;
        }

        private static uint? TryReadSystemOption(string key)
        {
            try
            {
                return DalamudServices.GameConfig.System.TryGetUInt(key, out var value) ? value : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool TryWriteSystemOption
        (
            string key,
            uint   value
        )
        {
            try
            {
                DalamudServices.GameConfig.System.Set(key, value);
                return true;
            }
            catch
            {
                // 忽略当前不可写的配置键。
                return false;
            }
        }
    }
}
