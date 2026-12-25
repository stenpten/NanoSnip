package main

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"syscall"
	"unsafe"
)

// Indexed by System.Windows.Input.Key. Values from WPF KeyInterop.VirtualKeyFromKey.
// Keep the existing numeric settings schema so upgrades preserve customized shortcuts.
var keys = [...]struct {
	vk    uintptr
	label string
}{
	{0, "None"},
	{3, "Cancel"},
	{8, "Back"},
	{9, "Tab"},
	{0, "LineFeed"},
	{12, "Clear"},
	{13, "Return"},
	{19, "Pause"},
	{20, "Capital"},
	{21, "KanaMode"},
	{23, "JunjaMode"},
	{24, "FinalMode"},
	{25, "HanjaMode"},
	{27, "Escape"},
	{28, "ImeConvert"},
	{29, "ImeNonConvert"},
	{30, "ImeAccept"},
	{31, "ImeModeChange"},
	{32, "Space"},
	{33, "PageUp"},
	{34, "Next"},
	{35, "End"},
	{36, "Home"},
	{37, "Left"},
	{38, "Up"},
	{39, "Right"},
	{40, "Down"},
	{41, "Select"},
	{42, "Print"},
	{43, "Execute"},
	{44, "PrintScreen"},
	{45, "Insert"},
	{46, "Delete"},
	{47, "Help"},
	{48, "0"},
	{49, "1"},
	{50, "2"},
	{51, "3"},
	{52, "4"},
	{53, "5"},
	{54, "6"},
	{55, "7"},
	{56, "8"},
	{57, "9"},
	{65, "A"},
	{66, "B"},
	{67, "C"},
	{68, "D"},
	{69, "E"},
	{70, "F"},
	{71, "G"},
	{72, "H"},
	{73, "I"},
	{74, "J"},
	{75, "K"},
	{76, "L"},
	{77, "M"},
	{78, "N"},
	{79, "O"},
	{80, "P"},
	{81, "Q"},
	{82, "R"},
	{83, "S"},
	{84, "T"},
	{85, "U"},
	{86, "V"},
	{87, "W"},
	{88, "X"},
	{89, "Y"},
	{90, "Z"},
	{91, "LWin"},
	{92, "RWin"},
	{93, "Apps"},
	{95, "Sleep"},
	{96, "NumPad0"},
	{97, "NumPad1"},
	{98, "NumPad2"},
	{99, "NumPad3"},
	{100, "NumPad4"},
	{101, "NumPad5"},
	{102, "NumPad6"},
	{103, "NumPad7"},
	{104, "NumPad8"},
	{105, "NumPad9"},
	{106, "Multiply"},
	{107, "Add"},
	{108, "Separator"},
	{109, "Subtract"},
	{110, "Decimal"},
	{111, "Divide"},
	{112, "F1"},
	{113, "F2"},
	{114, "F3"},
	{115, "F4"},
	{116, "F5"},
	{117, "F6"},
	{118, "F7"},
	{119, "F8"},
	{120, "F9"},
	{121, "F10"},
	{122, "F11"},
	{123, "F12"},
	{124, "F13"},
	{125, "F14"},
	{126, "F15"},
	{127, "F16"},
	{128, "F17"},
	{129, "F18"},
	{130, "F19"},
	{131, "F20"},
	{132, "F21"},
	{133, "F22"},
	{134, "F23"},
	{135, "F24"},
	{144, "NumLock"},
	{145, "Scroll"},
	{160, "LeftShift"},
	{161, "RightShift"},
	{162, "LeftCtrl"},
	{163, "RightCtrl"},
	{164, "LeftAlt"},
	{165, "RightAlt"},
	{166, "BrowserBack"},
	{167, "BrowserForward"},
	{168, "BrowserRefresh"},
	{169, "BrowserStop"},
	{170, "BrowserSearch"},
	{171, "BrowserFavorites"},
	{172, "BrowserHome"},
	{173, "VolumeMute"},
	{174, "VolumeDown"},
	{175, "VolumeUp"},
	{176, "MediaNextTrack"},
	{177, "MediaPreviousTrack"},
	{178, "MediaStop"},
	{179, "MediaPlayPause"},
	{180, "LaunchMail"},
	{181, "SelectMedia"},
	{182, "LaunchApplication1"},
	{183, "LaunchApplication2"},
	{186, ";"},
	{187, "="},
	{188, ","},
	{189, "-"},
	{190, "."},
	{191, "/"},
	{192, "`"},
	{193, "AbntC1"},
	{194, "AbntC2"},
	{219, "["},
	{220, "\\"},
	{221, "]"},
	{222, "'"},
	{223, "Oem8"},
	{226, "OemBackslash"},
	{229, "ImeProcessed"},
	{0, "System"},
	{240, "OemAttn"},
	{241, "OemFinish"},
	{242, "OemCopy"},
	{243, "DbeSbcsChar"},
	{244, "OemEnlw"},
	{245, "OemBackTab"},
	{246, "DbeNoRoman"},
	{247, "DbeEnterWordRegisterMode"},
	{248, "DbeEnterImeConfigureMode"},
	{249, "EraseEof"},
	{250, "Play"},
	{251, "DbeNoCodeInput"},
	{252, "NoName"},
	{253, "Pa1"},
	{254, "OemClear"},
	{0, "DeadCharProcessed"},
}

type settings struct {
	HotkeyModifiers       int
	HotkeyKey             int
	AutoStart             bool
	CheckUpdatesOnStartup bool
	SuppressInFullscreen  bool
	DefaultSaveFormat     string
}

// Match the Editor's WPF key rules, including keys represented by a nonzero
// virtual key that must never be registered as the main key (VK_PROCESSKEY).
func (s settings) validHotkey() bool {
	if s.HotkeyModifiers & ^15 != 0 || s.HotkeyKey <= 0 || s.HotkeyKey >= len(keys) {
		return false
	}
	vk := keys[s.HotkeyKey].vk
	switch vk {
	case 0, 0x1b, 0x5b, 0x5c, 0xa0, 0xa1, 0xa2, 0xa3, 0xa4, 0xa5, 0xe5:
		return false
	}
	return s.HotkeyModifiers != 0 || vk == 0x2c || vk >= 0x70 && vk <= 0x7b
}

func (s settings) label() string {
	parts := []string{}
	for _, part := range []struct {
		mask int
		name string
	}{{2, "Ctrl"}, {4, "Shift"}, {1, "Alt"}, {8, "Win"}} {
		if s.HotkeyModifiers&part.mask != 0 {
			parts = append(parts, part.name)
		}
	}
	return strings.Join(append(parts, keys[s.HotkeyKey].label), "+")
}

var configPath = filepath.Join(os.Getenv("LOCALAPPDATA"), "NanoSnip", "settings.json")
var defaults = settings{HotkeyModifiers: 6, HotkeyKey: 44, SuppressInFullscreen: true}

func loadSettings() (settings, error) {
	s := defaults
	data, err := os.ReadFile(configPath)
	if os.IsNotExist(err) {
		return s, nil
	}
	if err != nil {
		return s, err
	}
	if err = json.Unmarshal(data, &s); err != nil {
		return defaults, err
	}
	if !s.validHotkey() {
		return defaults, fmt.Errorf("无效的快捷键配置")
	}
	return s, nil
}

type captureSettings struct {
	AutoSaveCapture   bool
	LastSaveDirectory string
}

// A manual save can change the directory while the tray is running.
// Merge only explicitly submitted preferences into the latest file.
func saveSettings(s settings) error {
	return savePreferences(s, nil)
}

func savePreferences(s settings, capture *captureSettings) error {
	fields := map[string]json.RawMessage{}
	data, err := os.ReadFile(configPath)
	if err == nil {
		if err = json.Unmarshal(data, &fields); err != nil {
			return err
		}
	} else if !os.IsNotExist(err) {
		return err
	}
	if fields == nil {
		fields = make(map[string]json.RawMessage)
	}
	fields["HotkeyKey"], _ = json.Marshal(s.HotkeyKey)
	fields["HotkeyModifiers"], _ = json.Marshal(s.HotkeyModifiers)
	fields["AutoStart"], _ = json.Marshal(s.AutoStart)
	fields["CheckUpdatesOnStartup"], _ = json.Marshal(s.CheckUpdatesOnStartup)
	fields["SuppressInFullscreen"], _ = json.Marshal(s.SuppressInFullscreen)
	if s.DefaultSaveFormat != "" {
		fields["DefaultSaveFormat"], _ = json.Marshal(s.DefaultSaveFormat)
	}
	if capture != nil {
		fields["AutoSaveCapture"], _ = json.Marshal(capture.AutoSaveCapture)
		fields["LastSaveDirectory"], _ = json.Marshal(capture.LastSaveDirectory)
	}
	data, err = json.MarshalIndent(fields, "", "  ")
	if err != nil {
		return err
	}
	if err = os.MkdirAll(filepath.Dir(configPath), 0700); err != nil {
		return err
	}
	tmp := configPath + ".host.tmp"
	if err = os.WriteFile(tmp, data, 0600); err != nil {
		return err
	}
	return os.Rename(tmp, configPath)
}

var registry = syscall.NewLazyDLL("advapi32.dll")
var setValue = registry.NewProc("RegSetKeyValueW")
var deleteValue = registry.NewProc("RegDeleteKeyValueW")

const runPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run"

func autoEnabled() bool {
	var key syscall.Handle
	if syscall.RegOpenKeyEx(syscall.HKEY_CURRENT_USER, wide(runPath), 0, syscall.KEY_QUERY_VALUE, &key) != nil {
		return false
	}
	defer syscall.RegCloseKey(key)
	var size uint32
	return syscall.RegQueryValueEx(key, wide("NanoSnip"), nil, nil, nil, &size) == nil && size > 2
}

func setAuto(enabled bool) error {
	path, name := wide(runPath), wide("NanoSnip")
	var result uintptr
	if enabled {
		exe, err := os.Executable()
		if err != nil {
			return err
		}
		value, err := syscall.UTF16FromString("\"" + exe + "\"")
		if err != nil {
			return err
		}
		result, _, _ = setValue.Call(syscall.HKEY_CURRENT_USER, uintptr(unsafe.Pointer(path)), uintptr(unsafe.Pointer(name)), syscall.REG_SZ, uintptr(unsafe.Pointer(&value[0])), uintptr(len(value)*2))
	} else {
		result, _, _ = deleteValue.Call(syscall.HKEY_CURRENT_USER, uintptr(unsafe.Pointer(path)), uintptr(unsafe.Pointer(name)))
		if result == uintptr(syscall.ERROR_FILE_NOT_FOUND) {
			return nil
		}
	}
	if result != 0 {
		return syscall.Errno(result)
	}
	return nil
}
