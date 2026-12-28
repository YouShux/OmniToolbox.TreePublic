using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using OmenTools.OmenService;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager
{
    internal sealed class WaymarkHotkey
    (
        Settings config,
        Action   onToggleWindow
    )
    {
        private static readonly int[] BindableKeys = BuildBindableKeys();

        private bool capturing;
        private bool hotkeyHeld;
        private bool updateRegistered;
        private bool active;

        public bool IsCapturing => capturing;

        public void Register(FeatureLifetime lifetime)
        {
            active = true;
            lifetime.Add(() =>
            {
                active = false;
                capturing = false;
                hotkeyHeld = false;
                UnregisterUpdate();
            });
            SyncRegistration();
        }

        public void SyncRegistration()
        {
            var shouldRegister = active && (config.ToggleWindowHotkey != 0 || capturing);
            if (shouldRegister == updateRegistered)
                return;

            if (shouldRegister)
            {
                if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate))
                    throw new InvalidOperationException("Waymark manager hotkey registration failed.");
                updateRegistered = true;
            }
            else
            {
                UnregisterUpdate();
            }
        }

        public void StartCapture()
        {
            capturing = true;
            SyncRegistration();
        }

        public bool TryCapture()
        {
            if (!capturing)
                return false;

            if (IsDown(ESCAPE_KEY))
            {
                capturing = false;
                Release(ESCAPE_KEY);
                SyncRegistration();
                return false;
            }

            foreach (var key in BindableKeys)
            {
                if (!IsDown(key))
                    continue;

                config.ToggleWindowHotkey         = key;
                config.ToggleWindowHotkeyModifier = ReadCurrentModifier();
                capturing                         = false;
                Consume(key, config.ToggleWindowHotkeyModifier);
                SyncRegistration();
                return true;
            }

            return false;
        }

        public void Clear()
        {
            config.ToggleWindowHotkey         = 0;
            config.ToggleWindowHotkeyModifier = HotkeyModifier.None;
            capturing                         = false;
            hotkeyHeld                        = false;
            SyncRegistration();
        }

        public string FormatDisplay(string unboundLabel)
        {
            if (config.ToggleWindowHotkey == 0)
                return unboundLabel;

            var name = ((VirtualKey)config.ToggleWindowHotkey).ToString();
            if (name.StartsWith("KEY_", StringComparison.OrdinalIgnoreCase))
                name = name[4..];

            return config.ToggleWindowHotkeyModifier switch
            {
                HotkeyModifier.Control => $"Ctrl + {name}",
                HotkeyModifier.Shift   => $"Shift + {name}",
                HotkeyModifier.Alt     => $"Alt + {name}",
                _                      => name
            };
        }

        private void UnregisterUpdate()
        {
            if (!updateRegistered)
                return;
            updateRegistered = false;
            FrameworkManager.Instance().Unreg(OnFrameworkUpdate);
        }

        private void OnFrameworkUpdate(IFramework _)
        {
            var atkModule = RaptureAtkModule.Instance();
            if (capturing ||
                config.ToggleWindowHotkey == 0 ||
                ImGui.GetIO().WantTextInput ||
                atkModule != null && atkModule->IsTextInputActive())
            {
                hotkeyHeld = false;
                return;
            }

            if (Array.BinarySearch(BindableKeys, config.ToggleWindowHotkey) < 0 ||
                !IsDown(config.ToggleWindowHotkey) ||
                !IsConfiguredModifierPressed())
            {
                hotkeyHeld = false;
                return;
            }

            Consume(config.ToggleWindowHotkey, config.ToggleWindowHotkeyModifier);
            if (hotkeyHeld)
                return;

            hotkeyHeld = true;
            onToggleWindow();
        }

        private HotkeyModifier ReadCurrentModifier()
        {
            var control = IsDown(CONTROL_KEY) || IsDown(LEFT_CONTROL_KEY) || IsDown(RIGHT_CONTROL_KEY);
            var shift = IsDown(SHIFT_KEY) || IsDown(LEFT_SHIFT_KEY) || IsDown(RIGHT_SHIFT_KEY);
            var alt = IsDown(ALT_KEY) || IsDown(LEFT_ALT_KEY) || IsDown(RIGHT_ALT_KEY);
            if (control && !shift && !alt)
                return HotkeyModifier.Control;
            if (shift && !control && !alt)
                return HotkeyModifier.Shift;
            if (alt && !control && !shift)
                return HotkeyModifier.Alt;
            return HotkeyModifier.None;
        }

        private bool IsConfiguredModifierPressed()
        {
            var control = IsDown(CONTROL_KEY) || IsDown(LEFT_CONTROL_KEY) || IsDown(RIGHT_CONTROL_KEY);
            var shift = IsDown(SHIFT_KEY) || IsDown(LEFT_SHIFT_KEY) || IsDown(RIGHT_SHIFT_KEY);
            var alt = IsDown(ALT_KEY) || IsDown(LEFT_ALT_KEY) || IsDown(RIGHT_ALT_KEY);
            return config.ToggleWindowHotkeyModifier switch
            {
                HotkeyModifier.Control => control && !shift && !alt,
                HotkeyModifier.Shift   => shift && !control && !alt,
                HotkeyModifier.Alt     => alt && !control && !shift,
                _                      => !control && !shift && !alt
            };
        }

        private static void Consume(int key, HotkeyModifier modifier)
        {
            Release(key);
            switch (modifier)
            {
                case HotkeyModifier.Control:
                    Release(CONTROL_KEY);
                    Release(LEFT_CONTROL_KEY);
                    Release(RIGHT_CONTROL_KEY);
                    break;
                case HotkeyModifier.Shift:
                    Release(SHIFT_KEY);
                    Release(LEFT_SHIFT_KEY);
                    Release(RIGHT_SHIFT_KEY);
                    break;
                case HotkeyModifier.Alt:
                    Release(ALT_KEY);
                    Release(LEFT_ALT_KEY);
                    Release(RIGHT_ALT_KEY);
                    break;
            }
        }

        private static bool IsDown(int key)
        {
            var keyState = DalamudServices.KeyState;
            return keyState.IsVirtualKeyValid(key) && keyState[key];
        }

        private static void Release(int key)
        {
            var keyState = DalamudServices.KeyState;
            if (keyState.IsVirtualKeyValid(key))
                keyState[key] = false;
        }

        private static int[] BuildBindableKeys()
        {
            var keys = new List<int>(152);
            for (var key = 0x08; key <= 0x87; key++)
            {
                if (key is not (SHIFT_KEY or CONTROL_KEY or ALT_KEY or ESCAPE_KEY))
                    keys.Add(key);
            }

            for (var key = 0xBA; key <= 0xDF; key++)
                keys.Add(key);

            return [.. keys];
        }

        #region 常量

        private const int ESCAPE_KEY        = 0x1B;
        private const int SHIFT_KEY         = 0x10;
        private const int CONTROL_KEY       = 0x11;
        private const int ALT_KEY           = 0x12;
        private const int LEFT_SHIFT_KEY    = 0xA0;
        private const int RIGHT_SHIFT_KEY   = 0xA1;
        private const int LEFT_CONTROL_KEY  = 0xA2;
        private const int RIGHT_CONTROL_KEY = 0xA3;
        private const int LEFT_ALT_KEY      = 0xA4;
        private const int RIGHT_ALT_KEY     = 0xA5;

        #endregion
    }
}
