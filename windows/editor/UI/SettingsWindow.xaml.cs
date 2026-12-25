using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NanoSnip.Models;
using NanoSnip.Native;

namespace NanoSnip.UI;

public partial class SettingsWindow : Window
{
    private readonly Func<string, Task<string>> _request;
    private readonly (ToggleButton Chip, ModifierKeys Flag)[] _modifiers;
    private Hotkey _selection;
    private bool _syncing, _saving, _disconnected;
    private int _revision;
    private Uri? _download;
    private bool _closed;

    // One outstanding request per pipe. Drain the last probe before sending Done on cancel.
    internal Task PendingCheck { get; private set; } = Task.CompletedTask;

    public SettingsWindow(AppSettings settings, Func<string, Task<string>> request)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        _request = request;
        _modifiers = [(CtrlChip, ModifierKeys.Control), (ShiftChip, ModifierKeys.Shift),
                      (AltChip, ModifierKeys.Alt), (WinChip, ModifierKeys.Windows)];
        MainKeyCombo.ItemsSource = Hotkey.MainKeys.ToDictionary(key => key, AppSettings.FormatKeyName);
        MainKeyCombo.SelectionChanged += ManualChanged;
        foreach (var (chip, _) in _modifiers)
        {
            chip.Checked += ManualChanged;
            chip.Unchecked += ManualChanged;
        }

        AddPreset(Hotkey.Default);
        AddPreset(new(ModifierKeys.Alt, Key.A));
        AddPreset(new(ModifierKeys.Control | ModifierKeys.Alt, Key.A));
        AddPreset(new(ModifierKeys.None, Key.F1));

        AutoStartCheck.IsChecked = settings.AutoStart;
        AutoSaveCheck.IsChecked = settings.AutoSaveCapture;
        SuppressInFullscreenCheck.IsChecked = settings.SuppressInFullscreen;
        SaveDirectoryBox.Text = settings.LastSaveDirectory;
        StartupUpdateCheck.IsChecked = settings.CheckUpdatesOnStartup;
        var assembly = typeof(SettingsWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3);
        VersionText.Text = $"NanoSnip 截图工具  v{version}";
        FormatCombo.SelectedIndex = string.Equals(settings.DefaultSaveFormat, "jpg", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        var current = new Hotkey(settings.HotkeyModifiers, settings.HotkeyKey);
        SelectHotkey(current.IsValid ? current : Hotkey.Default);
    }

    private void ChooseDirectory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = FolderPicker.Pick(new WindowInteropHelper(this).Handle, SaveDirectoryBox.Text);
            if (path != null) SaveDirectoryBox.Text = path;
        }
        catch (Exception ex) { MessageBox.Show(this, "无法选择目录。" + ex.Message, "NanoSnip"); }
    }

    private void OpenDirectory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var directory = Directory.CreateDirectory(SaveDirectoryBox.Text);
            Process.Start(new ProcessStartInfo(directory.FullName) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, "无法打开目录。" + ex.Message, "NanoSnip"); }
    }

    private void AddPreset(Hotkey hotkey)
    {
        var button = new Button { Content = hotkey.Label.Replace(" ", ""), Style = (Style)FindResource("PresetChip") };
        button.Click += (_, _) => SelectHotkey(hotkey);
        Presets.Children.Add(button);
    }

    private void ManualChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || MainKeyCombo.SelectedValue is not Key key) return;
        var modifiers = ModifierKeys.None;
        foreach (var (chip, flag) in _modifiers)
            if (chip.IsChecked == true) modifiers |= flag;
        SelectHotkey(new(modifiers, key));
    }

    private void SyncModifiers(ModifierKeys modifiers)
    {
        _syncing = true;
        foreach (var (chip, flag) in _modifiers)
            chip.IsChecked = modifiers.HasFlag(flag);
        _syncing = false;
    }

    private void SelectHotkey(Hotkey choice)
    {
        _selection = choice;
        _revision++;
        HotkeyBox.Text = choice.Label;
        SyncModifiers(choice.Modifiers);
        _syncing = true;
        MainKeyCombo.SelectedValue = choice.MainKey;
        _syncing = false;
        SaveButton.IsEnabled = choice.IsValid && !_disconnected;
        if (!choice.IsValid)
        {
            ShowStatus("请添加修饰键。单键仅支持 F1–F12 和 PrintScreen。", true);
            return;
        }
        ShowStatus("正在检查快捷键…", false);
        PendingCheck = CheckAsync(PendingCheck, _revision);
    }

    private static ModifierKeys HeldModifiers()
    {
        var mods = Keyboard.Modifiers;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= ModifierKeys.Windows;
        return mods;
    }

    private void PreviewModifiers(ModifierKeys modifiers)
    {
        SyncModifiers(modifiers);
        HotkeyBox.Text = modifiers == ModifierKeys.None
            ? "正在录制，请按下组合键..."
            : AppSettings.FormatHotkey(modifiers, "...");
    }

    private void HotkeyBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        InputMethod.SetIsInputMethodEnabled(HotkeyBox, false);
        RecordingHint.Visibility = Visibility.Visible;
        HotkeyStatusText.Visibility = Visibility.Collapsed;
        PreviewModifiers(HeldModifiers());
    }

    private void HotkeyBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        RecordingHint.Visibility = Visibility.Collapsed;
        HotkeyStatusText.Visibility = Visibility.Visible;
        HotkeyBox.Text = _selection.Label;
        SyncModifiers(_selection.Modifiers);
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = Hotkey.ResolveKey(e.Key, e.ImeProcessedKey, e.SystemKey);
        var mods = HeldModifiers();
        if (key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift) return;
        e.Handled = true;
        if (!e.IsRepeat) RecordKey(key, mods);
    }

    internal void RecordKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Escape)
        {
            Form.Focus();
            return;
        }
        var flag = Hotkey.ModifierFor(key);
        if (flag != ModifierKeys.None)
        {
            PreviewModifiers(modifiers | flag);
            return;
        }
        if (!Hotkey.IsMainKey(key))
        {
            Form.Focus();
            ShowStatus("未识别主键，请重试或在下方手动选择。", true);
            return;
        }
        Form.Focus();
        SelectHotkey(new(modifiers, key));
    }

    private void HotkeyBox_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        var key = Hotkey.ResolveKey(e.Key, e.ImeProcessedKey, e.SystemKey);
        e.Handled = true;
        // Some keyboards only deliver a key-up for PrintScreen.
        if (key == Key.Snapshot) RecordKey(key, HeldModifiers());
        else if (Hotkey.ModifierFor(key) != ModifierKeys.None) PreviewModifiers(HeldModifiers());
    }

    private void ResetHotkey_Click(object sender, RoutedEventArgs e) => SelectHotkey(Hotkey.Default);

    private async Task<string> RequestAsync(string command)
    {
        if (!_disconnected)
        {
            try { return await _request(command); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                _disconnected = true;
                SaveButton.IsEnabled = false;
            }
        }
        return "Error 与托盘进程的连接已中断，请重新打开偏好设置。";
    }

    private async Task CheckAsync(Task previous, int revision)
    {
        await previous;
        if (revision != _revision) return;
        var reply = await RequestAsync($"CheckHotkey {_selection.Arguments}");
        if (revision == _revision && !_saving)
        {
            if (reply == "OK") ShowStatus("快捷键可用，保存后生效。", false);
            else ShowError(reply);
        }
    }

    private void ShowError(string reply) => ShowStatus(reply switch
    {
        "Conflict" => $"快捷键 {_selection.Label} 已被其他软件占用，请换一个组合键",
        _ when reply.StartsWith("Error ", StringComparison.Ordinal) => reply.Substring(6),
        _ => "托盘进程返回了未知响应，请重新打开偏好设置。"
    }, true);

    private void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatus.Text = "正在检查更新…";
        DownloadButton.Visibility = Visibility.Collapsed;
        _download = null;
        PendingCheck = CheckUpdateAsync(PendingCheck);
    }

    private async Task CheckUpdateAsync(Task previous)
    {
        await previous;
        if (_closed) return;
        var reply = await RequestAsync("CheckUpdate");
        if (_closed) return;
        CheckUpdateButton.IsEnabled = !_disconnected;
        const string prefix = "https://github.com/stenpten/NanoSnip/releases/tag/";
        var parts = reply.Split(new[] { ' ' }, 3);
        string tag = parts.Length > 1 ? parts[1] : "";
        string url = parts.Length > 2 ? parts[2] : "";
        switch (parts[0])
        {
            case "UpdateLatest" when parts.Length == 2:
                UpdateStatus.Text = $"已是最新版 v{tag}";
                break;
            case "UpdateAvailable" when parts.Length == 3 &&
                (url == prefix + tag || url == prefix + "v" + tag) &&
                tag.Length > 0 && tag.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '+') &&
                Uri.TryCreate(url, UriKind.Absolute, out var page):
                _download = page;
                UpdateStatus.Text = $"发现新版本 v{tag}";
                DownloadButton.Visibility = Visibility.Visible;
                break;
            default:
                UpdateStatus.Text = reply.StartsWith("UpdateError ", StringComparison.Ordinal) ? reply.Substring(12)
                    : reply.StartsWith("Error ", StringComparison.Ordinal) ? reply.Substring(6) : "检查失败，请稍后重试。";
                break;
        }
    }

    private void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_download is null) return;
        try { Process.Start(new ProcessStartInfo(_download.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception) { UpdateStatus.Text = "无法打开默认浏览器，请检查系统设置。"; }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || !_selection.IsValid || _disconnected) return;
        _saving = true;
        Form.IsEnabled = false;
        ShowStatus("正在保存设置…", false);
        var auto = AutoStartCheck.IsChecked == true ? 1 : 0;
        var format = FormatCombo.SelectedIndex == 1 ? "jpg" : "png";
        await PendingCheck;
        var updates = StartupUpdateCheck.IsChecked == true ? 1 : 0;
        var autoSave = AutoSaveCheck.IsChecked == true ? 1 : 0;
        var directory = Convert.ToBase64String(Encoding.UTF8.GetBytes(SaveDirectoryBox.Text));
        var suppress = SuppressInFullscreenCheck.IsChecked == true ? 1 : 0;
        var reply = await RequestAsync($"ApplySettings {_selection.Arguments} {auto} {format} {updates} {autoSave} {directory} {suppress}");
        _saving = false;
        if (reply == "OK") DialogResult = true;
        else
        {
            Form.IsEnabled = true;
            ShowError(reply);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_saving) e.Cancel = true;
        if (!e.Cancel) { _revision++; _closed = true; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowStatus(string message, bool isError)
    {
        HotkeyStatusText.Text = message;
        HotkeyStatusText.Foreground = new SolidColorBrush(
            isError ? Color.FromRgb(0xC5, 0x31, 0x2C) : Color.FromRgb(0x24, 0x5B, 0xDB));
    }
}
