using System.Windows.Input;

namespace NanoSnip.Models;

public sealed class AppSettings
{
    public ModifierKeys HotkeyModifiers { get; set; } = Hotkey.Default.Modifiers;
    public Key HotkeyKey { get; set; } = Hotkey.Default.MainKey;
    public bool AutoStart { get; set; } = false;
    public bool CheckUpdatesOnStartup { get; set; } = false;
    public bool AutoSaveCapture { get; set; } = false;
    public bool SuppressInFullscreen { get; set; } = true;
    public string LastSaveDirectory { get; set; } = DefaultDirectory;
    internal static string DefaultDirectory => Environment.GetFolderPath(
        Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify);
    public string DefaultSaveFormat { get; set; } = "png";
    public string ColorFormat { get; set; } = "HEX"; // HEX or RGB

    public string FormatHotkey() => FormatHotkey(HotkeyModifiers, FormatKeyName(HotkeyKey));

    internal static string FormatHotkey(ModifierKeys modifiers, string mainKey)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(mainKey);
        return string.Join(" + ", parts);
    }

    public static string FormatKeyName(Key key)
    {
        return key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            Key.OemTilde => "`",
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemPipe => "\\",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.Snapshot => "PrintScreen",
            _ => key.ToString()
        };
    }
}
