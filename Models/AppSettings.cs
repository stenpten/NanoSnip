using System.Windows.Input;

namespace NanoSnip.Models;

public sealed class AppSettings
{
    public ModifierKeys HotkeyModifiers { get; set; } = ModifierKeys.Control | ModifierKeys.Shift;
    public Key HotkeyKey { get; set; } = Key.A;
    public bool AutoStart { get; set; } = false;
    public string LastSaveDirectory { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    public string DefaultSaveFormat { get; set; } = "png";
    public string ColorFormat { get; set; } = "HEX"; // HEX or RGB

    public string FormatHotkey()
    {
        var parts = new List<string>();
        if (HotkeyModifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (HotkeyModifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (HotkeyModifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (HotkeyModifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(FormatKeyName(HotkeyKey));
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
