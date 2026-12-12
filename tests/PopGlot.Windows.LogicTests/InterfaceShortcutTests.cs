using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using PopGlot.Windows.Services;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Media;

namespace PopGlot.Windows.LogicTests;

internal static partial class Program
{
    private static ShellSettings RemappedInterfaceSettings() => ShellSettings.Default with
    {
        InterfaceModelHotkey = new(HotkeyBinding.ModAlt, 0x4D),
        InterfaceStyleHotkey = new(HotkeyBinding.ModAlt, 0x54),
        InterfaceSwapHotkey = new(HotkeyBinding.ModAlt, 0x4C),
        InterfaceWorkbenchHotkey = new(HotkeyBinding.ModAlt, 0x31),
        InterfaceLibraryHotkey = new(HotkeyBinding.ModAlt, 0x32),
        InterfaceSettingsHotkey = new(HotkeyBinding.ModAlt, 0xBC),
        InterfaceTranslateHotkey = new(HotkeyBinding.ModAlt, 0x0D),
        InterfaceSpeakHotkey = new(HotkeyBinding.ModAlt, 0x50),
    };

    private static void InterfaceShortcutsPersistAndRejectConflicts()
    {
        var directory = Path.Combine(TestIsolation.Root, $"interface-shortcuts-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "settings.json");
        try
        {
            var settings = RemappedInterfaceSettings();
            ShellSettingsStore.Save(settings, path);
            ShellSettingsStore.InvalidateCache();
            Equal(settings, ShellSettingsStore.Load(path), "every interface binding must survive disk reload");
            var originalBytes = File.ReadAllBytes(path);
            var invalidSets = new List<ShellSettings>
            {
                settings with { InterfaceModelHotkey = settings.InterfaceLibraryHotkey },
                settings with { InterfaceWorkbenchHotkey = settings.SelectionHotkey },
                ShellSettings.Default with { InterfaceModelHotkey = HotkeyBinding.InterfaceWorkbenchDefault },
            };
            foreach (var combination in new[]
            {
                "Ctrl+A", "Ctrl+C", "Ctrl+V", "Ctrl+X",
                "Ctrl+Z", "Ctrl+Y", "Ctrl+Shift+Z", "Ctrl+Left", "Ctrl+Shift+Right", "Ctrl+Back",
                "Ctrl+Delete", "Ctrl+Home", "Ctrl+End", "Ctrl+Insert", "Ctrl+Esc", "Ctrl+Space",
                "Ctrl+B", "Ctrl+I", "Ctrl+U", "Alt+Back", "Alt+Shift+Back",
            })
                invalidSets.Add(settings with
                {
                    InterfaceTranslateHotkey = HotkeyBinding.Parse(combination, HotkeyBinding.InterfaceTranslateDefault),
                });
            foreach (var invalid in invalidSets)
            {
                True(invalid.ValidateHotkeys() is not null, "conflicting bindings must fail form validation");
                var rejected = false;
                try { ShellSettingsStore.Save(invalid, path); }
                catch (InvalidOperationException) { rejected = true; }
                True(rejected, "the persistence boundary must reject a conflicting binding");
                True(originalBytes.SequenceEqual(File.ReadAllBytes(path)), "rejection must happen before writing");
                True(!File.Exists(path + ".tmp"), "rejection must not leave a temporary settings file");
            }
            File.WriteAllText(path, "{\"SchemaVersion\":3}");
            ShellSettingsStore.InvalidateCache();
            var upgraded = ShellSettingsStore.Load(path);
            Equal(HotkeyBinding.InterfaceWorkbenchDefault, upgraded.InterfaceWorkbenchHotkey);
            Equal(HotkeyBinding.InterfaceLibraryDefault, upgraded.InterfaceLibraryHotkey);
            Equal(HotkeyBinding.InterfaceEnginesDefault, upgraded.InterfaceEnginesHotkey);
            Equal(HotkeyBinding.InterfaceSettingsDefault, upgraded.InterfaceSettingsHotkey);
            Equal(HotkeyBinding.InterfaceTranslateDefault, upgraded.InterfaceTranslateHotkey);
            Equal(HotkeyBinding.InterfaceSpeakDefault, upgraded.InterfaceSpeakHotkey);
            Equal(HotkeyBinding.InterfaceCopyResultDefault, upgraded.InterfaceCopyResultHotkey);
            Equal(HotkeyBinding.InterfaceRetryDefault, upgraded.InterfaceRetryHotkey);
            Equal(HotkeyBinding.InterfaceStarDefault, upgraded.InterfaceStarHotkey);
            Equal(HotkeyBinding.InterfaceClearDefault, upgraded.InterfaceClearHotkey);
            Equal(HotkeyBinding.InterfaceThemeDefault, upgraded.InterfaceThemeHotkey);
        }
        finally
        {
            ShellSettingsStore.InvalidateCache();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }




}
