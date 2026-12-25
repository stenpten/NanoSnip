using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NanoSnip.Models;
using NanoSnip.UI;

internal static partial class Program
{
    private static void HotkeyRules()
    {
        Check(Hotkey.ResolveKey(Key.ImeProcessed, Key.Q, Key.F2) == Key.Q, "IME key");
        Check(Hotkey.ResolveKey(Key.System, Key.Q, Key.OemComma) == Key.OemComma, "Alt system key");
        Check(Hotkey.ResolveKey(Key.D5, Key.Q, Key.F2) == Key.D5, "normal key");
        foreach (var key in new[] { Key.None, Key.ImeProcessed, Key.System, Key.DeadCharProcessed, Key.LeftShift,
            Key.RightAlt, Key.LeftCtrl, Key.LWin, Key.RWin, Key.Escape, (Key)999 })
            Check(!new Hotkey(ModifierKeys.Control, key).IsValid, $"invalid main key {key}");
        foreach (var key in new[] { Key.A, Key.D9, Key.OemPlus, Key.F13, Key.F24 })
            Check(!new Hotkey(ModifierKeys.None, key).IsValid, $"unmodified {key}");
        foreach (var key in new[] { Key.F1, Key.F12, Key.Snapshot })
            Check(new Hotkey(ModifierKeys.None, key).IsValid, $"single {key}");
        Check(!new Hotkey((ModifierKeys)16, Key.A).IsValid, "unknown flags");
        var choices = Hotkey.MainKeys.ToHashSet();
        foreach (var key in new[] { Key.A, Key.Z, Key.D0, Key.D9, Key.F1, Key.F24, Key.Snapshot,
            Key.OemQuotes, Key.OemComma, Key.OemPipe, Key.OemPlus, Key.OemTilde })
            for (int mask = 1; mask <= 15; mask++)
                Check(choices.Contains(key) && new Hotkey((ModifierKeys)mask, key).IsValid, $"missing {mask} {key}");
        Pass("IME, System, modifiers, symbols, function keys and PrintScreen");
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task HotkeyControls()
    {
        var slow = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<string>();
        var window = new SettingsWindow(new AppSettings(), cmd =>
        {
            requests.Add(cmd);
            return requests.Count == 1 ? slow.Task : Task.FromResult("OK");
        });
        Check(!InputMethod.GetIsInputMethodEnabled(window.HotkeyBox), "IME enabled");
        Check(window.CtrlChip.IsChecked == true && window.ShiftChip.IsChecked == true &&
            window.MainKeyCombo.SelectedValue is Key.A, "initial binding");
        window.RecordKey(Key.RightShift, ModifierKeys.Control);
        Check(window.HotkeyBox.Text == "Ctrl + Shift + ..." && requests.Count == 1, "modifier preview");
        window.RecordKey(Hotkey.ResolveKey(Key.ImeProcessed, Key.OemComma, Key.None),
            ModifierKeys.Windows | ModifierKeys.Alt);
        Check(window.HotkeyBox.Text == "Alt + Win + ," && window.WinChip.IsChecked == true &&
            window.AltChip.IsChecked == true && window.CtrlChip.IsChecked == false &&
            window.ShiftChip.IsChecked == false && window.MainKeyCombo.SelectedValue is Key.OemComma,
            "record to controls");
        window.MainKeyCombo.SelectedValue = Key.D3;
        window.AltChip.IsChecked = false;
        Check(window.HotkeyBox.Text == "Win + 3", "manual to display");
        window.WinChip.IsChecked = false;
        Check(!window.SaveButton.IsEnabled && window.HotkeyBox.Text == "3", "invalid draft");
        window.MainKeyCombo.SelectedValue = Key.Snapshot;
        Check(window.SaveButton.IsEnabled && window.HotkeyBox.Text == "PrintScreen", "standalone snapshot");
        var presets = window.Presets.Children.OfType<Button>().ToArray();
        Check(presets.Length == 4, "presets");
        foreach (var preset in presets)
        {
            Click(preset);
            Check(window.HotkeyBox.Text.Replace(" ", "") == (string)preset.Content, "preset sync");
        }
        Check(requests.Count == 1, "overlapping checks");
        slow.SetResult("Conflict");
        await window.PendingCheck;
        Check(requests.SequenceEqual(new[] { "CheckHotkey 6 44", "CheckHotkey 0 90" })
            && window.HotkeyStatusText.Text.Contains("可用"), "stale validation");
        window.Close();

        var last = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        var cancelled = new SettingsWindow(new AppSettings(), _ => { count++; return last.Task; });
        cancelled.RecordKey(Key.F2, ModifierKeys.None);
        cancelled.Close();
        last.SetResult("OK");
        await cancelled.PendingCheck;
        Check(count == 1, "cancel sent a queued request");
        Pass("recording preview, two-way controls, presets, stale replies and cancel");
    }

    private static void HotkeySave()
    {
        const string directory = @"D:\我的 截图";
        string suffix = " 1 " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(directory));
        var commands = new List<string>();
        var window = new SettingsWindow(new AppSettings(), cmd =>
        {
            commands.Add(cmd);
            return Task.FromResult(cmd == "ApplySettings 6 44 1 jpg 1" + suffix + " 1" ? "Conflict" : "OK");
        }) { ShowInTaskbar = false, Opacity = 0 };
        // Exercise the real modal window and its click handlers without sending OS input.
        Exception? failure = null;
        window.ContentRendered += (_, _) =>
        {
            try
            {
                window.HotkeyBox.Focus();
                Check(window.HotkeyBox.IsKeyboardFocused && window.HotkeyBox.Text.StartsWith("正在录制")
                    && !InputMethod.GetIsInputMethodEnabled(window.HotkeyBox), "focus did not start recording");
                window.RecordKey(Key.LWin, ModifierKeys.None);
                Check(window.HotkeyBox.Text == "Win + ...", "Win preview");
                window.RecordKey(Key.Escape, ModifierKeys.None);
                Check(!window.HotkeyBox.IsKeyboardFocused && window.HotkeyBox.Text == "Ctrl + Shift + A"
                    && window.WinChip.IsChecked == false, "Escape did not restore selection");
                Check(window.AutoSaveCheck.IsChecked == false && window.SaveDirectoryBox.IsReadOnly &&
                      window.SaveDirectoryBox.Text == AppSettings.DefaultDirectory, "initial capture settings");
                window.AutoSaveCheck.IsChecked = true;
                Check(window.SuppressInFullscreenCheck.IsChecked == true, "fullscreen DND default");
                window.SaveDirectoryBox.Text = directory;
                window.AutoStartCheck.IsChecked = true;
                window.StartupUpdateCheck.IsChecked = true;
                window.FormatCombo.SelectedIndex = 1;
                Click(window.SaveButton);
                Check(window.IsVisible && window.SaveButton.IsEnabled &&
                    window.HotkeyStatusText.Text == "快捷键 Ctrl + Shift + A 已被其他软件占用，请换一个组合键",
                    "conflict closed dialog or missing feedback");
                window.RecordKey(Key.F1, ModifierKeys.None);
                window.SuppressInFullscreenCheck.IsChecked = false;
                Click(window.SaveButton);
                Check(!window.IsVisible, "acknowledged save left dialog open");
            }
            catch (Exception ex) { failure = ex; window.Close(); }
        };
        bool? saved = window.ShowDialog();
        if (failure != null) throw failure;
        Check(saved == true && commands.SequenceEqual(new[] { "CheckHotkey 6 44", "ApplySettings 6 44 1 jpg 1" + suffix + " 1",
            "CheckHotkey 0 90", "ApplySettings 0 90 1 jpg 1" + suffix + " 0" }), "save protocol");
        Pass("modal conflict stays open, retry closes only on Host acknowledgement");
    }
}
