using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NanoSnip.Models;
using WpfColor = System.Windows.Media.Color;
using WpfKey = System.Windows.Input.Key;

namespace NanoSnip.UI;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;

    private ModifierKeys _pendingModifiers;
    private WpfKey _pendingKey;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();

        _settings = settings;

        _pendingModifiers = settings.HotkeyModifiers;
        _pendingKey = settings.HotkeyKey;

        UpdateHotkeyBox();
        AutoStartCheck.IsChecked = settings.AutoStart;
        FormatCombo.SelectedIndex = string.Equals(settings.DefaultSaveFormat, "jpg", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

    }

    private void UpdateHotkeyBox()
    {
        var temp = new AppSettings { HotkeyModifiers = _pendingModifiers, HotkeyKey = _pendingKey };
        HotkeyBox.Text = temp.FormatHotkey();
    }

    private void HotkeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        WpfKey key = e.Key == WpfKey.System ? e.SystemKey : e.Key;

        // Ignore pure modifier presses
        if (key is WpfKey.LeftCtrl or WpfKey.RightCtrl
            or WpfKey.LeftAlt or WpfKey.RightAlt
            or WpfKey.LeftShift or WpfKey.RightShift
            or WpfKey.LWin or WpfKey.RWin
            or WpfKey.Escape)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        bool isFunctionKey = key is >= WpfKey.F1 and <= WpfKey.F24 or WpfKey.Snapshot;

        // Require at least one modifier unless it's an F-key or PrintScreen
        if (mods == ModifierKeys.None && !isFunctionKey)
        {
            ShowStatus("普通字母/数字键请搭配 Ctrl / Alt / Shift 使用（或直接使用 F1~F12）", isError: true);
            return;
        }

        _pendingModifiers = mods;
        _pendingKey = key;
        UpdateHotkeyBox();
        ShowStatus("点击“保存设置”立即生效", isError: false);
    }

    private void ResetHotkey_Click(object sender, RoutedEventArgs e)
    {
        _pendingModifiers = ModifierKeys.Control | ModifierKeys.Shift;
        _pendingKey = WpfKey.A;
        UpdateHotkeyBox();
        ShowStatus("已恢复默认快捷键 Ctrl + Shift + A，请点击“保存设置”生效", isError: false);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (KeyInterop.VirtualKeyFromKey(_pendingKey) == 0)
        {
            ShowStatus("请选择有效的快捷键。", true);
            return;
        }

        _settings.HotkeyModifiers = _pendingModifiers;
        _settings.HotkeyKey = _pendingKey;
        _settings.AutoStart = AutoStartCheck.IsChecked == true;
        _settings.DefaultSaveFormat = (FormatCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "png";

        if (!Services.SettingsService.Save(_settings))
        {
            ShowStatus("无法保存设置，请检查配置目录权限。", true);
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void ShowStatus(string message, bool isError)
    {
        HotkeyStatusText.Text = message;
        HotkeyStatusText.Foreground = new SolidColorBrush(
            isError ? WpfColor.FromRgb(0xF5, 0x4A, 0x45) : WpfColor.FromRgb(0x33, 0x70, 0xFF));
        HotkeyStatusText.Visibility = Visibility.Visible;
    }
}
