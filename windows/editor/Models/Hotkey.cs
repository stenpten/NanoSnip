using System.Windows.Input;

namespace NanoSnip.Models;

internal readonly record struct Hotkey(ModifierKeys Modifiers, Key MainKey)
{
    public static readonly Hotkey Default = new(ModifierKeys.Control | ModifierKeys.Shift, Key.A);

    public static Key ResolveKey(Key key, Key imeProcessedKey, Key systemKey) =>
        key == Key.ImeProcessed ? imeProcessedKey : (key == Key.System ? systemKey : key);

    public static ModifierKeys ModifierFor(Key key) => key switch
    {
        Key.LeftCtrl or Key.RightCtrl => ModifierKeys.Control,
        Key.LeftShift or Key.RightShift => ModifierKeys.Shift,
        Key.LeftAlt or Key.RightAlt => ModifierKeys.Alt,
        Key.LWin or Key.RWin => ModifierKeys.Windows,
        _ => ModifierKeys.None
    };

    public static bool IsMainKey(Key key) =>
        key is > Key.None and < Key.DeadCharProcessed and not (Key.ImeProcessed or Key.System or Key.Escape)
        && ModifierFor(key) == ModifierKeys.None && KeyInterop.VirtualKeyFromKey(key) != 0;

    public bool IsValid => ((int)Modifiers & ~15) == 0 && IsMainKey(MainKey)
        && (Modifiers != ModifierKeys.None || MainKey is >= Key.F1 and <= Key.F12 or Key.Snapshot);

    public static IEnumerable<Key> MainKeys => ((Key[])Enum.GetValues(typeof(Key))).Distinct().Where(IsMainKey)
        .OrderBy(key => key switch
        {
            >= Key.A and <= Key.Z => 0,
            >= Key.D0 and <= Key.D9 => 1,
            >= Key.F1 and <= Key.F12 => 2,
            Key.Snapshot => 3,
            >= Key.OemSemicolon and <= Key.OemBackslash => 4,
            >= Key.F13 and <= Key.F24 => 5,
            _ => 6
        });

    public string Label => AppSettings.FormatHotkey(Modifiers, AppSettings.FormatKeyName(MainKey));
    public string Arguments => $"{(int)Modifiers} {(int)MainKey}";
}
