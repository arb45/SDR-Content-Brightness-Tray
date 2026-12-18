using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

class SDRContentBrightnessTray : Form {

    // ===================== CCD API (Connecting and Configuring Displays) =====================
    [DllImport("user32.dll")]
    static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SDR_WHITE_LEVEL requestPacket);

    [DllImport("user32.dll")]
    static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_SDR_WHITE_LEVEL setPacket);

    [DllImport("user32.dll")]
    static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO requestPacket);

    // ===================== DPI Awareness =====================
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [DllImport("shcore.dll")]
    static extern int SetProcessDpiAwareness(int awareness);

    // ===================== Fallback: DwmpSDRToHDRBoost (undocumented, ordinal 171) =====================
    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("dwmapi.dll", EntryPoint = "#171")]
    static extern int DwmpSDRToHDRBoost(IntPtr monitor, double brightness);

    // ===================== Global hotkey registration =====================
    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    static extern uint MapVirtualKeyEx(uint uCode, uint uMapType, IntPtr dwhkl);

    // ===================== Dark title bar for the settings window =====================
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // ===================== CCD Structures =====================
    [StructLayout(LayoutKind.Sequential)]
    struct LUID {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_RATIONAL {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_PATH_SOURCE_INFO {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_PATH_TARGET_INFO {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public int outputTechnology;
        public int rotation;
        public int scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public int scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_PATH_INFO {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    // We only need adapterId from mode info; pad the rest to match the 64-byte native size.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    struct DISPLAYCONFIG_MODE_INFO {
        public int infoType;
        public uint id;
        public LUID adapterId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_DEVICE_INFO_HEADER {
        public int type;
        public int size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_SDR_WHITE_LEVEL {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint SDRWhiteLevel; // 1000 = 1.0x = 80 nits
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_SET_SDR_WHITE_LEVEL {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint SDRWhiteLevel;
        public byte finalValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;          // bit 0 = supported, bit 1 = enabled
        public int colorEncoding;
        public int bitsPerColorChannel;
    }

    struct DisplayTarget {
        public LUID adapterId;
        public uint targetId;
    }

    // ===================== Constants =====================
    const uint QDC_ONLY_ACTIVE_PATHS = 2;
    const int DEVICE_INFO_GET_ADVANCED_COLOR_INFO = 9;
    const int DEVICE_INFO_GET_SDR_WHITE_LEVEL = 11;
    // Private packet used by Windows' HDR SDR content brightness slider.
    const int DEVICE_INFO_SET_SDR_WHITE_LEVEL = unchecked((int)0xFFFFFFEE);

    const int WM_HOTKEY = 0x0312;
    const uint MOD_ALT     = 0x0001;
    const uint MOD_CONTROL = 0x0002;
    const uint MOD_SHIFT   = 0x0004;
    const uint MOD_WIN     = 0x0008;

    const int WM_SYSCOMMAND = 0x0112;
    const int SC_KEYMENU    = 0xF100;
    const int DWMWA_USE_IMMERSIVE_DARK_MODE  = 20;
    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    // Level shortcuts use ids 1..MAX_LEVELS; these are the step shortcuts.
    const int HOTKEY_ID_STEP_UP   = 101;
    const int HOTKEY_ID_STEP_DOWN = 102;

    const string RUN_VALUE_NAME = "SDRContentBrightnessTray"; // our entry under the registry Run key

    const int MAX_LEVELS      = 12;
    const int TRAY_TEXT_LIMIT = 63; // NotifyIcon.Text throws above this length

    // SDR white level range: 0% maps to 1.0x (80 nits), 100% maps to 6.0x (480 nits)
    const int SDR_WL_MIN = 1000;
    const int SDR_WL_MAX = 6000;

    // ===================== Display state =====================
    static bool lastSetUsedDwm = false;

    NotifyIcon     trayIcon;
    SliderPopup    popup;
    SettingsForm   settingsForm;
    LevelIndicator indicator;

    AppSettings settings;
    List<int> registeredHotkeyIds = new List<int>();
    Dictionary<int, int> hotkeyPercents = new Dictionary<int, int>(); // level hotkey id -> percent

    protected override void SetVisibleCore(bool value) {
        base.SetVisibleCore(false); // the main form only hosts the tray icon and hotkeys
    }

    // ===================== Display enumeration =====================
    static bool TryGetDisplayTargets(out DisplayTarget[] targets) {
        targets = new DisplayTarget[0];

        uint pathCount, modeCount;
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount) != 0)
            return false;

        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
            return false;

        var allTargets = new List<DisplayTarget>();
        var advancedColorTargets = new List<DisplayTarget>();

        for (uint pathIndex = 0; pathIndex < pathCount; pathIndex++) {
            var ci = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
            ci.header.type      = DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
            ci.header.size      = Marshal.SizeOf(typeof(DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO));
            ci.header.adapterId = paths[pathIndex].targetInfo.adapterId;
            ci.header.id        = paths[pathIndex].targetInfo.id;

            bool advancedColorEnabled = DisplayConfigGetDeviceInfo(ref ci) == 0 && (ci.value & 0x2) != 0;

            var target = new DisplayTarget();
            target.adapterId = paths[pathIndex].targetInfo.adapterId;
            target.targetId = paths[pathIndex].targetInfo.id;

            allTargets.Add(target);
            if (advancedColorEnabled)
                advancedColorTargets.Add(target);
        }

        if (advancedColorTargets.Count > 0)
            targets = advancedColorTargets.ToArray();
        else if (allTargets.Count > 0)
            targets = allTargets.ToArray();

        return targets.Length > 0;
    }

    // ===================== Brightness get / set =====================
    static int ReadSdrWhiteLevel() {
        int whiteLevel;
        return TryReadSdrWhiteLevel(out whiteLevel) ? whiteLevel : SDR_WL_MIN;
    }

    static bool TryReadSdrWhiteLevel(out int whiteLevel) {
        whiteLevel = SDR_WL_MIN;

        DisplayTarget[] targets;
        if (!TryGetDisplayTargets(out targets)) return false;

        for (int targetIndex = 0; targetIndex < targets.Length; targetIndex++) {
            if (TryReadSdrWhiteLevel(targets[targetIndex], out whiteLevel))
                return true;
        }

        return false;
    }

    static bool TryReadSdrWhiteLevel(DisplayTarget target, out int whiteLevel) {
        whiteLevel = SDR_WL_MIN;
        var info   = new DISPLAYCONFIG_SDR_WHITE_LEVEL();
        info.header.type      = DEVICE_INFO_GET_SDR_WHITE_LEVEL;
        info.header.size      = Marshal.SizeOf(typeof(DISPLAYCONFIG_SDR_WHITE_LEVEL));
        info.header.adapterId = target.adapterId;
        info.header.id        = target.targetId;

        if (DisplayConfigGetDeviceInfo(ref info) != 0)
            return false;

        whiteLevel = (int)info.SDRWhiteLevel;
        return true;
    }

    static int WhiteLevelToPercent(int wl) {
        int pct = (int)Math.Round((wl - SDR_WL_MIN) * 100.0 / (SDR_WL_MAX - SDR_WL_MIN));
        return Math.Max(0, Math.Min(100, pct));
    }

    static int PercentToWhiteLevel(int pct) {
        pct = Math.Max(0, Math.Min(100, pct));
        return SDR_WL_MIN + (int)(pct / 100.0 * (SDR_WL_MAX - SDR_WL_MIN));
    }

    static void SetBrightness(int percent) {
        if (TrySetBrightnessSystem(percent, 1)) {
            lastSetUsedDwm = false;
            return;
        }

        lastSetUsedDwm = TrySetBrightnessDwm(percent);
    }

    static void PreviewBrightness(int percent) {
        TrySetBrightnessDwm(percent);
    }

    static bool TrySetBrightnessSystem(int percent, byte finalValue) {
        DisplayTarget[] targets;
        if (!TryGetDisplayTargets(out targets)) return false;

        bool setAtLeastOneTarget = false;
        uint whiteLevel = (uint)PercentToWhiteLevel(percent);

        for (int targetIndex = 0; targetIndex < targets.Length; targetIndex++) {
            var info = new DISPLAYCONFIG_SET_SDR_WHITE_LEVEL();
            info.header.type      = DEVICE_INFO_SET_SDR_WHITE_LEVEL;
            info.header.size      = Marshal.SizeOf(typeof(DISPLAYCONFIG_SET_SDR_WHITE_LEVEL));
            info.header.adapterId = targets[targetIndex].adapterId;
            info.header.id        = targets[targetIndex].targetId;
            info.SDRWhiteLevel    = whiteLevel;
            info.finalValue       = finalValue;

            if (DisplayConfigSetDeviceInfo(ref info) == 0)
                setAtLeastOneTarget = true;
        }

        return setAtLeastOneTarget;
    }

    static bool TrySetBrightnessDwm(int percent) {
        double boost = 1.0 + (percent / 100.0) * 5.0;
        bool applied = false;

        try {
            MonitorEnumProc enumProc = delegate(IntPtr monitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData) {
                if (monitor != IntPtr.Zero) {
                    DwmpSDRToHDRBoost(monitor, boost);
                    applied = true;
                }
                return true;
            };

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, enumProc, IntPtr.Zero);

            if (!applied) {
                IntPtr monitor = MonitorFromWindow(IntPtr.Zero, 1);
                if (monitor != IntPtr.Zero) {
                    DwmpSDRToHDRBoost(monitor, boost);
                    applied = true;
                }
            }
        }
        catch {
            return false;
        }

        return applied;
    }

    // ===================== Settings =====================
    class BrightnessLevel {
        public int  Percent;
        public uint Modifiers;        // MOD_* flags
        public Keys Key = Keys.None;  // Keys.None = no shortcut

        public bool   HasHotkey  { get { return Key != Keys.None; } }
        public string HotkeyText { get { return HotkeyToText(Modifiers, Key); } }
    }

    class AppSettings {
        public List<BrightnessLevel> Levels = new List<BrightnessLevel>();

        public int  StepPercent = 10;         // size of one step up / step down
        public uint StepUpModifiers;
        public Keys StepUpKey = Keys.None;
        public uint StepDownModifiers;
        public Keys StepDownKey = Keys.None;

        public bool ShowSlider       = true;  // slider in the popup
        public bool ShowLevelButtons = true;  // level buttons in the popup, level items in the tray menu
        public bool ShowStepButtons;          // step buttons in the popup, step items in the tray menu
        public bool ShowIndicator    = true;  // on-screen indicator when a shortcut is used
        public bool StartWithWindows;         // lives in the registry Run key, not in the settings file
    }

    // Settings live next to the exe as "<exe name>.settings.ini", so deleting the program's folder
    // leaves no file behind.
    static string settingsPath = Path.ChangeExtension(Application.ExecutablePath, ".settings.ini");

    // The default shortcuts are Alt plus the three letter keys right above it. The first of those
    // is Z on QWERTY layouts but Y on QWERTZ ones (Czech, German), so the current layout decides.
    static List<BrightnessLevel> DefaultLevels() {
        const uint SCANCODE_LEFT_OF_X = 0x2C, MAPVK_VSC_TO_VK = 1;

        Keys firstKey = Keys.Z;
        try {
            if (MapVirtualKeyEx(SCANCODE_LEFT_OF_X, MAPVK_VSC_TO_VK, GetKeyboardLayout(0)) == (uint)Keys.Y)
                firstKey = Keys.Y;
        }
        catch {}

        var list = new List<BrightnessLevel>();
        list.Add(new BrightnessLevel { Percent = 0,   Modifiers = MOD_ALT, Key = firstKey });
        list.Add(new BrightnessLevel { Percent = 50,  Modifiers = MOD_ALT, Key = Keys.X });
        list.Add(new BrightnessLevel { Percent = 100, Modifiers = MOD_ALT, Key = Keys.C });
        return list;
    }

    // File format: "name=value" lines. Each level is "level=<percent>,<shortcut>"; shortcuts may be empty.
    // Anything missing or unreadable keeps its default, so older files stay valid.
    static AppSettings LoadSettings() {
        var loaded = new AppSettings();
        loaded.StartWithWindows = IsStartWithWindowsEnabled();

        string[] lines = null;
        try {
            if (File.Exists(settingsPath)) lines = File.ReadAllLines(settingsPath);
        }
        catch {}

        if (lines == null) {
            loaded.Levels = DefaultLevels();
            return loaded;
        }

        foreach (string rawLine in lines) {
            string line = rawLine.Trim();
            int equalsAt = line.IndexOf('=');
            if (equalsAt <= 0 || line[0] == '#') continue;

            string name  = line.Substring(0, equalsAt).Trim().ToLowerInvariant();
            string value = line.Substring(equalsAt + 1).Trim();
            int number;

            switch (name) {
                case "level":
                    BrightnessLevel level = ParseLevel(value);
                    if (level != null && loaded.Levels.Count < MAX_LEVELS) loaded.Levels.Add(level);
                    break;
                case "step":
                    if (int.TryParse(value, out number) && number >= 1 && number <= 100) loaded.StepPercent = number;
                    break;
                case "stepup":       TryParseHotkey(value, out loaded.StepUpModifiers,   out loaded.StepUpKey);   break;
                case "stepdown":     TryParseHotkey(value, out loaded.StepDownModifiers, out loaded.StepDownKey); break;
                case "slider":       loaded.ShowSlider       = value != "0"; break;
                case "levelbuttons": loaded.ShowLevelButtons = value != "0"; break;
                case "stepbuttons":  loaded.ShowStepButtons  = value != "0"; break;
                case "indicator":    loaded.ShowIndicator    = value != "0"; break;
            }
        }
        return loaded;
    }

    // Parses "<percent>,<shortcut>"; returns null when the percent is not a number from 0 to 100.
    static BrightnessLevel ParseLevel(string value) {
        int    comma       = value.IndexOf(',');
        string percentText = comma < 0 ? value : value.Substring(0, comma);
        string hotkeyText  = comma < 0 ? ""    : value.Substring(comma + 1);

        int percent;
        if (!int.TryParse(percentText.Trim(), out percent) || percent < 0 || percent > 100) return null;

        var level = new BrightnessLevel { Percent = percent };
        TryParseHotkey(hotkeyText, out level.Modifiers, out level.Key);
        return level;
    }

    static void SaveSettings(AppSettings toSave) {
        var lines = new List<string>();
        lines.Add("# SDR Content Brightness Tray settings");
        lines.Add("# level=<percent>,<shortcut>   (shortcuts may be empty)");
        foreach (BrightnessLevel level in toSave.Levels)
            lines.Add("level=" + level.Percent + "," + level.HotkeyText);
        lines.Add("step=" + toSave.StepPercent);
        lines.Add("stepup=" + HotkeyToText(toSave.StepUpModifiers, toSave.StepUpKey));
        lines.Add("stepdown=" + HotkeyToText(toSave.StepDownModifiers, toSave.StepDownKey));
        lines.Add("slider=" + (toSave.ShowSlider ? "1" : "0"));
        lines.Add("levelbuttons=" + (toSave.ShowLevelButtons ? "1" : "0"));
        lines.Add("stepbuttons=" + (toSave.ShowStepButtons ? "1" : "0"));
        lines.Add("indicator=" + (toSave.ShowIndicator ? "1" : "0"));

        File.WriteAllLines(settingsPath, lines.ToArray());

        // The Run entry is only ever changed here, on Save, never at startup.
        if (toSave.StartWithWindows) {
            if (!IsStartWithWindowsEnabled())
                SetStartWithWindows(true); // also replaces an entry that points somewhere else
        }
        else if (IsStartWithWindowsEnabled() || IsRunEntryStale()) {
            SetStartWithWindows(false);    // also clears an entry left behind by a moved or deleted exe
        }
    }

    // ===================== Start with Windows (per-user registry Run entry) =====================
    static string runKeyPath      = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string approvedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    // The exe path stored in our Run entry, or null when there is no entry.
    static string ReadRunEntryTarget() {
        using (RegistryKey run = Registry.CurrentUser.OpenSubKey(runKeyPath)) {
            string value = run == null ? null : run.GetValue(RUN_VALUE_NAME) as string;
            if (value == null) return null;

            value = value.Trim();
            if (value.StartsWith("\"")) {
                int closingQuote = value.IndexOf('"', 1);
                value = closingQuote > 0 ? value.Substring(1, closingQuote - 1) : value.Substring(1);
            }
            return value;
        }
    }

    // True when the entry points at an exe that no longer exists, i.e. the program was moved or deleted.
    static bool IsRunEntryStale() {
        try {
            string target = ReadRunEntryTarget();
            return target != null && !File.Exists(target);
        }
        catch {
            return false;
        }
    }

    // True when this exe is set to start with Windows: the entry exists, points here and is not switched off.
    static bool IsStartWithWindowsEnabled() {
        try {
            string target = ReadRunEntryTarget();
            if (target == null || !string.Equals(target, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                return false;

            // Task Manager and Settings > Startup switch an entry off here without deleting it;
            // an odd first byte means "disabled".
            using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(approvedKeyPath)) {
                byte[] state = approved == null ? null : approved.GetValue(RUN_VALUE_NAME) as byte[];
                if (state != null && state.Length > 0 && (state[0] & 1) != 0) return false;
            }
            return true;
        }
        catch {
            return false;
        }
    }

    static void SetStartWithWindows(bool enabled) {
        using (RegistryKey run = Registry.CurrentUser.CreateSubKey(runKeyPath)) {
            if (enabled)
                run.SetValue(RUN_VALUE_NAME, "\"" + Application.ExecutablePath + "\"");
            else
                run.DeleteValue(RUN_VALUE_NAME, false);
        }
        // Drop any "disabled" marker so that enabling here really takes effect.
        using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(approvedKeyPath, true)) {
            if (approved != null) approved.DeleteValue(RUN_VALUE_NAME, false);
        }
    }

    static string HotkeyToText(uint modifiers, Keys key) {
        if (key == Keys.None) return "";

        var text = new StringBuilder();
        if ((modifiers & MOD_CONTROL) != 0) text.Append("Ctrl+");
        if ((modifiers & MOD_ALT)     != 0) text.Append("Alt+");
        if ((modifiers & MOD_SHIFT)   != 0) text.Append("Shift+");
        if ((modifiers & MOD_WIN)     != 0) text.Append("Win+");
        text.Append(KeyName(key));
        return text.ToString();
    }

    static string KeyName(Keys key) {
        if (key >= Keys.D0 && key <= Keys.D9) return (key - Keys.D0).ToString();
        switch (key) {
            case Keys.Return:  return "Enter";
            case Keys.Prior:   return "PageUp";
            case Keys.Next:    return "PageDown";
            case Keys.Capital: return "CapsLock";
            case Keys.Back:    return "Backspace";
        }
        return key.ToString();
    }

    static bool TryParseHotkey(string text, out uint modifiers, out Keys key) {
        modifiers = 0;
        key = Keys.None;
        if (text == null) return false;

        uint parsedModifiers = 0;
        string[] parts = text.Split('+');
        for (int i = 0; i < parts.Length - 1; i++) {
            switch (parts[i].Trim().ToLowerInvariant()) {
                case "ctrl":
                case "control": parsedModifiers |= MOD_CONTROL; break;
                case "alt":     parsedModifiers |= MOD_ALT;     break;
                case "shift":   parsedModifiers |= MOD_SHIFT;   break;
                case "win":     parsedModifiers |= MOD_WIN;     break;
                default:        return false;
            }
        }

        Keys parsedKey;
        if (!TryParseKey(parts[parts.Length - 1].Trim(), out parsedKey)) return false;

        modifiers = parsedModifiers;
        key = parsedKey;
        return true;
    }

    static bool TryParseKey(string name, out Keys key) {
        key = Keys.None;
        if (name.Length == 1 && name[0] >= '0' && name[0] <= '9') {
            key = Keys.D0 + (name[0] - '0');
            return true;
        }
        if (string.Equals(name, "Backspace", StringComparison.OrdinalIgnoreCase)) {
            key = Keys.Back;
            return true;
        }

        Keys parsed;
        if (!Enum.TryParse<Keys>(name, true, out parsed)) return false;
        if (parsed == Keys.None || !Enum.IsDefined(typeof(Keys), parsed)) return false;
        if ((parsed & Keys.Modifiers) != 0 || IsModifierKey(parsed)) return false;

        key = parsed;
        return true;
    }

    static bool IsModifierKey(Keys key) {
        return key == Keys.ShiftKey   || key == Keys.LShiftKey   || key == Keys.RShiftKey
            || key == Keys.ControlKey || key == Keys.LControlKey || key == Keys.RControlKey
            || key == Keys.Menu       || key == Keys.LMenu       || key == Keys.RMenu
            || key == Keys.LWin       || key == Keys.RWin;
    }

    // ===================== Constructor =====================
    SDRContentBrightnessTray() {
        ShowInTaskbar = false;

        settings = LoadSettings();

        int currentPercent = WhiteLevelToPercent(ReadSdrWhiteLevel());
        popup = new SliderPopup(currentPercent, UpdateTooltip, OpenSettings, ApplyBrightness);
        UpdatePopupLayout();

        trayIcon = new NotifyIcon {
            Icon    = CreateBrightnessIcon(),
            Visible = true,
            ContextMenuStrip = new ContextMenuStrip()
        };
        RebuildTrayMenu();
        UpdateTooltip();

        trayIcon.MouseClick += (s, e) => {
            if (e.Button == MouseButtons.Left) {
                if (popup.Visible)
                    popup.Hide();
                else
                    popup.ShowNear(Cursor.Position);
            }
        };

        List<string> failed = RegisterHotkeys();
        if (failed.Count > 0)
            MessageBox.Show(
                "Failed to register " + string.Join(", ", failed) + ".\n"
                + "Another app may be using " + (failed.Count == 1 ? "it" : "them") + ". You can change shortcuts in Settings.",
                "SDR Content Brightness", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void RebuildTrayMenu() {
        ToolStripItemCollection items = trayIcon.ContextMenuStrip.Items;
        for (int i = items.Count - 1; i >= 0; i--)
            items[i].Dispose(); // also removes the item from the menu

        // The level and step items follow the same options as their buttons in the popup.
        if (settings.ShowLevelButtons && settings.Levels.Count > 0) {
            foreach (BrightnessLevel level in settings.Levels) {
                int percent = level.Percent;
                var item = new ToolStripMenuItem("Set " + percent + "%", null, (s, e) => ApplyBrightness(percent));
                if (level.HasHotkey)
                    item.ShortcutKeyDisplayString = level.HotkeyText;
                items.Add(item);
            }
            items.Add("-");
        }

        if (settings.ShowStepButtons) {
            int step = settings.StepPercent;
            var stepUp   = new ToolStripMenuItem("Step up " + step + "%", null, (s, e) => ApplyBrightness(StepTarget(+step)));
            var stepDown = new ToolStripMenuItem("Step down " + step + "%", null, (s, e) => ApplyBrightness(StepTarget(-step)));
            if (settings.StepUpKey != Keys.None)
                stepUp.ShortcutKeyDisplayString = HotkeyToText(settings.StepUpModifiers, settings.StepUpKey);
            if (settings.StepDownKey != Keys.None)
                stepDown.ShortcutKeyDisplayString = HotkeyToText(settings.StepDownModifiers, settings.StepDownKey);
            items.Add(stepUp);
            items.Add(stepDown);
            items.Add("-");
        }

        items.Add("Settings\u2026", null, (s, e) => OpenSettings());
        items.Add("-");
        items.Add("Exit", null, (s, e) => { trayIcon.Visible = false; Application.Exit(); });
    }

    // The popup shows the slider if enabled, the step buttons if enabled, and one button per
    // distinct level, lowest first (none when that option is off).
    void UpdatePopupLayout() {
        var percents = new List<int>();
        if (settings.ShowLevelButtons) {
            foreach (BrightnessLevel level in settings.Levels) {
                if (!percents.Contains(level.Percent))
                    percents.Add(level.Percent);
            }
            percents.Sort();
        }

        // Shortcut text per level for the button tooltips; levels sharing a percent list all of theirs.
        var shortcuts = new Dictionary<int, string>();
        foreach (BrightnessLevel level in settings.Levels) {
            if (!level.HasHotkey) continue;
            string others;
            shortcuts[level.Percent] = shortcuts.TryGetValue(level.Percent, out others)
                ? others + ", " + level.HotkeyText
                : level.HotkeyText;
        }

        popup.SetLayout(settings.ShowSlider, settings.ShowStepButtons ? settings.StepPercent : 0, percents, shortcuts,
            HotkeyToText(settings.StepDownModifiers, settings.StepDownKey),
            HotkeyToText(settings.StepUpModifiers, settings.StepUpKey));
    }

    // ===================== Hotkeys =====================
    // Registers the level and step shortcuts; returns the ones that could not be registered.
    List<string> RegisterHotkeys() {
        var failed = new List<string>();
        if (IsDisposed || Disposing) return failed;

        UnregisterHotkeys();
        for (int i = 0; i < settings.Levels.Count; i++) {
            BrightnessLevel level = settings.Levels[i];
            if (TryRegisterHotkey(i + 1, level.Modifiers, level.Key, failed))
                hotkeyPercents[i + 1] = level.Percent;
        }
        TryRegisterHotkey(HOTKEY_ID_STEP_UP,   settings.StepUpModifiers,   settings.StepUpKey,   failed);
        TryRegisterHotkey(HOTKEY_ID_STEP_DOWN, settings.StepDownModifiers, settings.StepDownKey, failed);
        return failed;
    }

    // Returns true when registered; an empty shortcut is skipped, a refused one is added to failed.
    bool TryRegisterHotkey(int id, uint modifiers, Keys key, List<string> failed) {
        if (key == Keys.None) return false;

        if (RegisterHotKey(Handle, id, modifiers, (uint)key)) {
            registeredHotkeyIds.Add(id);
            return true;
        }
        failed.Add(HotkeyToText(modifiers, key));
        return false;
    }

    void UnregisterHotkeys() {
        if (IsHandleCreated) {
            foreach (int id in registeredHotkeyIds)
                UnregisterHotKey(Handle, id);
        }
        registeredHotkeyIds.Clear();
        hotkeyPercents.Clear();
    }

    protected override void WndProc(ref Message m) {
        if (m.Msg == WM_HOTKEY)
            OnHotkey(m.WParam.ToInt32());
        base.WndProc(ref m);
    }

    void OnHotkey(int id) {
        int percent;
        if (id == HOTKEY_ID_STEP_UP)        percent = StepTarget(+settings.StepPercent);
        else if (id == HOTKEY_ID_STEP_DOWN) percent = StepTarget(-settings.StepPercent);
        else if (!hotkeyPercents.TryGetValue(id, out percent)) return;

        ApplyBrightness(percent);
        if (settings.ShowIndicator)
            ShowIndicator(percent);
    }

    // The level one step up or down from the current brightness.
    int StepTarget(int delta) {
        return Math.Max(0, Math.Min(100, CurrentPercent() + delta));
    }

    int CurrentPercent() {
        // The DWM fallback does not change the value Windows reports, so use the slider's value then.
        int whiteLevel;
        if (!lastSetUsedDwm && TryReadSdrWhiteLevel(out whiteLevel))
            return WhiteLevelToPercent(whiteLevel);
        return popup.Value;
    }

    void ShowIndicator(int percent) {
        if (indicator == null || indicator.IsDisposed)
            indicator = new LevelIndicator();
        indicator.ShowLevel(percent);
    }

    void ApplyBrightness(int percent) {
        SetBrightness(percent);
        popup.SetSliderValue(percent);
        UpdateTooltip();
    }

    void UpdateTooltip() {
        trayIcon.Text = TooltipText();
    }

    string TooltipText() {
        string api  = lastSetUsedDwm ? "DWM fallback" : "Windows SDR";
        string text = "SDR Content Brightness (" + api + ")";

        // The tray tooltip is short, so list only as many shortcuts as fit.
        string separator = "\n";
        foreach (BrightnessLevel level in settings.Levels) {
            if (!level.HasHotkey) continue;

            string entry = level.HotkeyText + " = " + level.Percent + "%";
            if (text.Length + separator.Length + entry.Length > TRAY_TEXT_LIMIT) {
                if (text.Length + 2 <= TRAY_TEXT_LIMIT) text += " \u2026";
                break;
            }
            text += separator + entry;
            separator = "  ";
        }
        return text;
    }

    // ===================== Settings window =====================
    void OpenSettings() {
        if (settingsForm == null || settingsForm.IsDisposed) {
            settings.StartWithWindows = IsStartWithWindowsEnabled(); // may have been changed in Task Manager
            settingsForm = new SettingsForm(settings, TryApplySettings);

            // Our own shortcuts are released while the window is active, otherwise pressing one
            // in a shortcut box would change the brightness instead of being captured.
            settingsForm.Activated  += (s, e) => UnregisterHotkeys();
            settingsForm.Deactivate += (s, e) => RegisterHotkeys();
            settingsForm.FormClosed += (s, e) => RegisterHotkeys();
            settingsForm.Show();
        }

        if (settingsForm.WindowState == FormWindowState.Minimized)
            settingsForm.WindowState = FormWindowState.Normal;
        settingsForm.Activate();
    }

    // Called by the settings window on Save. Returns null on success, otherwise an error message.
    // On return the shortcuts are registered only if it succeeded, because on failure the settings
    // window stays open and active.
    string TryApplySettings(AppSettings newSettings) {
        AppSettings oldSettings = settings;
        settings = newSettings;

        List<string> failed = RegisterHotkeys();
        if (failed.Count > 0) {
            UnregisterHotkeys();
            settings = oldSettings;
            return "Could not register " + string.Join(", ", failed) + ". Another app may be using "
                + (failed.Count == 1 ? "it" : "them") + ".";
        }

        RebuildTrayMenu();
        UpdateTooltip();
        UpdatePopupLayout();

        try {
            SaveSettings(settings);
        }
        catch (Exception ex) {
            UnregisterHotkeys();
            return "Applied, but the settings could not be saved: " + ex.Message;
        }
        return null;
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
        UnregisterHotkeys();
        trayIcon.Visible = false;
        base.OnFormClosing(e);
    }

    // ===================== Tray Icon =====================
    static Icon CreateBrightnessIcon() {
        int size = SystemInformation.SmallIconSize.Width;
        var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp)) {
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            float s = size / 16f; // scale factor relative to 16px base
            using (var brush = new SolidBrush(Color.White))
            using (var pen = new Pen(Color.White, 1.6f * s)) {
                float circleR = 3f * s;
                float cx = size / 2f, cy = size / 2f;
                g.FillEllipse(brush, cx - circleR, cy - circleR, circleR * 2, circleR * 2);

                for (int i = 0; i < 8; i++) {
                    double angle = i * Math.PI / 4;
                    float x1 = cx + (float)(Math.Cos(angle) * 5.5f * s);
                    float y1 = cy + (float)(Math.Sin(angle) * 5.5f * s);
                    float x2 = cx + (float)(Math.Cos(angle) * 7.2f * s);
                    float y2 = cy + (float)(Math.Sin(angle) * 7.2f * s);
                    g.DrawLine(pen, x1, y1, x2, y2);
                }
            }
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    // ===================== Slider Popup =====================
    class SliderPopup : Form {
        TrackBar slider;
        Label valueLabel;
        Timer previewTimer;
        Timer commitTimer;
        Label gearButton;
        List<LevelButton> levelButtons = new List<LevelButton>();
        ToolTip buttonTips = new ToolTip(); // shows each button's shortcut on hover
        Font levelFont = new Font("Segoe UI", 8.25f);
        Action settingsChanged;
        Action openSettings;
        Action<int> applyLevel;
        int pendingPreviewPercent = -1;
        int lastCommittedPercent;
        int baseHeight;
        float dpiScale = 1f;
        bool suppressSliderEvents = false;

        // A button that never takes focus, so the keyboard stays on the slider.
        class LevelButton : Button {
            public int Percent;
            public LevelButton() {
                SetStyle(ControlStyles.Selectable, false);
            }
        }

        public SliderPopup(int initialPercent, Action settingsChangedCallback, Action openSettingsCallback, Action<int> applyLevelCallback) {
            settingsChanged = settingsChangedCallback;
            openSettings    = openSettingsCallback;
            applyLevel      = applyLevelCallback;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition   = FormStartPosition.Manual;
            ShowInTaskbar    = false;
            TopMost          = true;
            BackColor        = Color.FromArgb(32, 32, 32);
            ForeColor        = Color.White;
            DoubleBuffered   = true;

            // Scale pixel layout by system DPI (fonts in points are already DPI-aware)
            float dpi;
            using (var g = CreateGraphics()) { dpi = g.DpiX; }
            float d = dpi / 96f;
            dpiScale = d;

            int W = (int)(260 * d), H = (int)(80 * d);
            Size = new Size(W, H);
            baseHeight = H;

            var title = new Label {
                Text      = "SDR Content Brightness",
                Font      = new Font("Segoe UI", 9f, FontStyle.Regular),
                ForeColor = Color.FromArgb(180, 180, 180),
                AutoSize  = true,
                Location  = new Point((int)(14*d), (int)(8*d))
            };

            // Settings (gear) button. The glyph comes from the icon font that ships with Windows 10/11.
            var gearFont = new Font("Segoe MDL2 Assets", 10f);
            string gearGlyph = "\uE713";
            if (gearFont.Name != "Segoe MDL2 Assets") { // font missing: fall back to the Unicode gear
                gearFont.Dispose();
                gearFont  = new Font("Segoe UI Symbol", 10f);
                gearGlyph = "\u2699";
            }

            int gearSize = (int)(22*d);
            gearButton = new Label {
                Text      = gearGlyph,
                Font      = gearFont,
                ForeColor = Color.FromArgb(180, 180, 180),
                TextAlign = ContentAlignment.MiddleCenter,
                AutoSize  = false,
                Size      = new Size(gearSize, gearSize),
                Location  = new Point(title.Left + title.PreferredSize.Width + (int)(1*d), (int)(7*d)), // just right of the title
                Cursor    = Cursors.Hand
            };
            gearButton.MouseEnter += (s, e) => gearButton.ForeColor = Color.White;
            gearButton.MouseLeave += (s, e) => gearButton.ForeColor = Color.FromArgb(180, 180, 180);
            gearButton.Click      += (s, e) => { if (openSettings != null) openSettings(); };
            new ToolTip().SetToolTip(gearButton, "Settings");

            valueLabel = new Label {
                Text      = initialPercent + "%",
                Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.White,
                AutoSize  = true
            };
            PositionValueLabel(d);

            slider = new TrackBar {
                Minimum       = 0,
                Maximum       = 100,
                Value         = Math.Max(0, Math.Min(100, initialPercent)),
                TickFrequency = 10,
                TickStyle     = TickStyle.None,
                AutoSize      = false, // otherwise the control forces a taller height with dead space below the thumb
                Location      = new Point((int)(10*d), (int)(34*d)),
                Size          = new Size((int)(240*d), (int)(28*d)),
                BackColor     = Color.FromArgb(32, 32, 32)
            };

            lastCommittedPercent = slider.Value;

            previewTimer = new Timer { Interval = 33 };
            previewTimer.Tick += (s, e) => {
                if (pendingPreviewPercent >= 0) {
                    int pct = pendingPreviewPercent;
                    pendingPreviewPercent = -1;
                    PreviewBrightness(pct);
                }
            };
            previewTimer.Start();

            commitTimer = new Timer { Interval = 250 };
            commitTimer.Tick += (s, e) => CommitSliderValue();

            slider.ValueChanged += (s, e) => {
                HighlightCurrentLevel();
                if (suppressSliderEvents) return;

                int pct = slider.Value;
                valueLabel.Text = pct + "%";
                PositionValueLabel(dpiScale);
                pendingPreviewPercent = pct;

                commitTimer.Stop();
                commitTimer.Start();
            };

            slider.MouseUp += (s, e) => CommitSliderValue();

            Controls.Add(title);
            Controls.Add(valueLabel);
            Controls.Add(gearButton);
            Controls.Add(slider);

            Deactivate += (s, e) => {
                CommitSliderValue();
                Hide();
            };
        }

        void PositionValueLabel(float d) {
            int lblW = valueLabel.PreferredSize.Width;
            int lblH = valueLabel.PreferredSize.Height;
            valueLabel.Size     = new Size(lblW, lblH);
            valueLabel.Location = new Point(Size.Width - (int)(14*d) - lblW, (int)(8*d));
        }

        public int Value {
            get { return slider.Value; }
        }

        // Shows or hides the slider, rebuilds the buttons below it and resizes the popup to fit.
        // A step of 0 means no step buttons; an empty list means no level buttons.
        // The shortcut texts (empty or missing when none is set) become the buttons' tooltips.
        public void SetLayout(bool showSlider, int stepPercent, List<int> percents, Dictionary<int, string> levelShortcuts,
                              string stepDownShortcut, string stepUpShortcut) {
            slider.Visible = showSlider;

            buttonTips.RemoveAll();
            foreach (LevelButton old in levelButtons) {
                Controls.Remove(old);
                old.Dispose();
            }
            levelButtons.Clear();

            float d = dpiScale;
            int left = (int)(14*d), gap = (int)(4*d), buttonHeight = (int)(24*d);
            // Buttons go below the slider control (never under it), or right below the title row without it.
            int top = showSlider ? slider.Bottom + (int)(4*d) : (int)(36*d);
            int available = Width - 2 * left;
            int firstTop  = top;

            // Step down / step up share one row above the level buttons.
            if (stepPercent > 0) {
                int half = (available - gap) / 2;
                AddButton("\u2212 " + stepPercent + "%", -1, new Rectangle(left, top, half, buttonHeight),
                    stepDownShortcut, (s, e) => StepBy(-stepPercent));
                AddButton("+ " + stepPercent + "%", -1, new Rectangle(left + available - half, top, half, buttonHeight),
                    stepUpShortcut, (s, e) => StepBy(+stepPercent));
                top += buttonHeight + gap;
            }

            int rowCount  = (percents.Count + 4) / 5;                                        // at most 5 per row
            int perRow    = rowCount == 0 ? 0 : (percents.Count + rowCount - 1) / rowCount;  // rows of even length

            for (int i = 0; i < percents.Count; i++) {
                int percent = percents[i];
                int column = i % perRow, row = i / perRow;
                int x1 = left + (available + gap) * column / perRow;
                int x2 = left + (available + gap) * (column + 1) / perRow - gap;

                string shortcut;
                levelShortcuts.TryGetValue(percent, out shortcut);
                AddButton(percent + "%", percent, new Rectangle(x1, top + row * (buttonHeight + gap), x2 - x1, buttonHeight),
                    shortcut, (s, e) => { if (applyLevel != null) applyLevel(percent); });
            }

            int buttonRows = rowCount + (stepPercent > 0 ? 1 : 0);
            int height;
            if (buttonRows > 0)  height = firstTop + buttonRows * (buttonHeight + gap) - gap + (int)(12*d);
            else if (showSlider) height = baseHeight;
            else                 height = (int)(38*d); // title row only
            Size = new Size(Width, height);

            HighlightCurrentLevel();
            Invalidate();
        }

        // Adds a popup button. Step buttons pass -1 as the percent, so they are never marked as current.
        void AddButton(string text, int percent, Rectangle bounds, string shortcut, EventHandler click) {
            var button = new LevelButton {
                Percent   = percent,
                Text      = text,
                Font      = levelFont,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(45, 45, 45),
                Bounds    = bounds
            };
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(60, 60, 60);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(75, 75, 75);
            button.Click += click;
            if (!string.IsNullOrEmpty(shortcut))
                buttonTips.SetToolTip(button, shortcut);

            levelButtons.Add(button);
            Controls.Add(button);
        }

        // Moves the brightness one step from the value the popup currently shows.
        void StepBy(int delta) {
            if (applyLevel != null) applyLevel(Math.Max(0, Math.Min(100, slider.Value + delta)));
        }

        // Marks the button whose level matches the slider.
        void HighlightCurrentLevel() {
            foreach (LevelButton button in levelButtons) {
                bool current = button.Percent == slider.Value;
                button.ForeColor = current ? Color.White : Color.FromArgb(200, 200, 200);
                button.FlatAppearance.BorderColor = current ? Color.FromArgb(96, 205, 255) : Color.FromArgb(70, 70, 70);
            }
        }

        public void SetSliderValue(int percent) {
            if (percent < slider.Minimum) percent = slider.Minimum;
            if (percent > slider.Maximum) percent = slider.Maximum;

            suppressSliderEvents = true;
            try {
                pendingPreviewPercent = -1;
                commitTimer.Stop();
                slider.Value = percent;
                valueLabel.Text = percent + "%";
                lastCommittedPercent = percent;
                PositionValueLabel(dpiScale);
            }
            finally {
                suppressSliderEvents = false;
            }
        }

        void CommitSliderValue() {
            commitTimer.Stop();
            pendingPreviewPercent = -1;

            int pct = slider.Value;
            if (pct == lastCommittedPercent)
                return;

            SetBrightness(pct);
            lastCommittedPercent = pct;
            if (settingsChanged != null)
                settingsChanged();
        }

        public void ShowNear(Point cursor) {
            // Keep the whole popup inside the working area, clear of the taskbar. Both are topmost
            // windows, and whenever the shell raises the taskbar again it would cover any part of
            // the popup that overlaps it.
            var area = Screen.FromPoint(cursor).WorkingArea;
            int gap = (int)(8 * dpiScale);
            int x = cursor.X - Width / 2;
            int y = cursor.Y - Height - gap;
            if (y < area.Top) y = cursor.Y + gap; // no room above the cursor, so go below it
            x = Math.Max(area.Left, Math.Min(x, area.Right - Width));
            y = Math.Max(area.Top + gap, Math.Min(y, area.Bottom - Height - gap));
            Location = new Point(x, y);
            Show();
            Activate();
        }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            using (var pen = new Pen(Color.FromArgb(60, 60, 60), 1))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }

    // ===================== Settings Window =====================
    class SettingsForm : Form {
        static readonly Color WindowColor  = Color.FromArgb(32, 32, 32);
        static readonly Color FieldColor   = Color.FromArgb(45, 45, 45);
        static readonly Color HoverColor   = Color.FromArgb(60, 60, 60);
        static readonly Color BorderColor  = Color.FromArgb(85, 85, 85);
        static readonly Color DividerColor = Color.FromArgb(55, 55, 55);
        static readonly Color DimColor     = Color.FromArgb(180, 180, 180);
        static readonly Color AccentColor  = Color.FromArgb(96, 205, 255);
        static readonly Color ErrorColor   = Color.FromArgb(255, 153, 164);

        class LevelRow {
            public TextBox   Percent;
            public Label     PercentSign;
            public HotkeyBox Hotkey;
            public Button    Remove;
        }

        Func<AppSettings, string> applySettings;
        List<LevelRow> rows = new List<LevelRow>();
        float dpiScale = 1f;

        // Left column: brightness levels
        Label  titleLabel, hintLabel, levelHeader, shortcutHeader, emptyLabel;
        Button addButton;

        // Right column: step shortcuts and options
        Label        stepTitle, stepHintLabel, actionHeader, stepShortcutHeader, stepUpLabel, stepDownLabel, stepSizeLabel, stepSizeSign, optionsTitle;
        HotkeyBox    stepUpBox, stepDownBox;
        TextBox      stepSizeBox;
        DarkCheckBox startupCheck, sliderCheck, levelButtonsCheck, stepButtonsCheck, indicatorCheck;

        // Bottom, across both columns
        Label     statusLabel;
        Button    saveButton, cancelButton;
        Rectangle divider; // line between the two columns

        // applySettingsCallback applies and saves the edited settings; it returns null or an error message.
        public SettingsForm(AppSettings current, Func<AppSettings, string> applySettingsCallback) {
            applySettings = applySettingsCallback;

            Text            = "SDR Content Brightness Settings";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox     = false;
            StartPosition   = FormStartPosition.CenterScreen;
            AutoScaleMode   = AutoScaleMode.None;
            BackColor       = WindowColor;
            ForeColor       = Color.White;
            Font            = new Font("Segoe UI", 9f);
            DoubleBuffered  = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch {}

            // Scale pixel layout by system DPI (fonts in points are already DPI-aware)
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) { dpiScale = g.DpiX / 96f; }

            var sectionFont = new Font("Segoe UI Semibold", 10.5f);
            statusLabel = new Label { Text = "", ForeColor = ErrorColor };

            // ---- left column ----
            titleLabel = new Label { Text = "Brightness levels", Font = sectionFont };
            hintLabel  = new Label {
                Text      = "Define your favorite levels to easily set them.",
                ForeColor = DimColor
            };
            levelHeader    = new Label { Text = "Level",    ForeColor = DimColor };
            shortcutHeader = new Label { Text = "Shortcut", ForeColor = DimColor };
            emptyLabel     = new Label { Text = "No levels yet.", ForeColor = DimColor };

            addButton = MakeButton("+ Add level");
            addButton.Click += (s, e) => {
                if (rows.Count >= MAX_LEVELS) {
                    ShowStatus("You can have up to " + MAX_LEVELS + " levels.");
                    return;
                }
                LevelRow row = AddRow(50, 0, Keys.None);
                statusLabel.Text = "";
                Relayout();
                row.Percent.Focus();
                row.Percent.SelectAll();
            };

            // ---- right column ----
            stepTitle     = new Label { Text = "Brightness steps", Font = sectionFont };
            stepHintLabel = new Label { Text = "Adjust the current value.", ForeColor = DimColor };
            stepUpLabel   = new Label { Text = "Step up" };
            stepDownLabel = new Label { Text = "Step down" };
            actionHeader       = new Label { Text = "Action",   ForeColor = DimColor };
            stepShortcutHeader = new Label { Text = "Shortcut", ForeColor = DimColor };
            stepSizeLabel = new Label { Text = "Step size" };
            stepSizeSign  = new Label { Text = "%", ForeColor = DimColor };
            stepUpBox     = MakeHotkeyBox(current.StepUpModifiers, current.StepUpKey);
            stepDownBox   = MakeHotkeyBox(current.StepDownModifiers, current.StepDownKey);
            stepSizeBox   = MakeNumberBox(current.StepPercent);

            optionsTitle      = new Label { Text = "Other options", Font = sectionFont };
            startupCheck      = new DarkCheckBox { Text = "Start with Windows", Checked = current.StartWithWindows };
            sliderCheck       = new DarkCheckBox { Text = "Show slider in the popup", Checked = current.ShowSlider };
            levelButtonsCheck = new DarkCheckBox { Text = "Show level actions in the popup and tray menu", Checked = current.ShowLevelButtons };
            stepButtonsCheck  = new DarkCheckBox { Text = "Show step actions in the popup and tray menu", Checked = current.ShowStepButtons };
            indicatorCheck    = new DarkCheckBox { Text = "Show indicator after using a shortcut", Checked = current.ShowIndicator };

            // ---- bottom ----
            saveButton   = MakeButton("Save");
            cancelButton = MakeButton("Cancel");
            saveButton.Click   += (s, e) => Save();
            cancelButton.Click += (s, e) => Close();

            Controls.AddRange(new Control[] {
                titleLabel, hintLabel, levelHeader, shortcutHeader, emptyLabel, addButton,
                stepTitle, stepHintLabel, actionHeader, stepShortcutHeader, stepUpLabel, stepDownLabel, stepSizeLabel, stepSizeSign,
                stepUpBox, stepDownBox, stepSizeBox,
                optionsTitle, startupCheck, sliderCheck, levelButtonsCheck, stepButtonsCheck, indicatorCheck,
                statusLabel, saveButton, cancelButton
            });

            foreach (BrightnessLevel level in current.Levels)
                AddRow(level.Percent, level.Modifiers, level.Key);

            AcceptButton  = saveButton;
            CancelButton  = cancelButton;
            ActiveControl = saveButton;
            Relayout();
        }

        int S(int pixels) {
            return (int)Math.Round(pixels * dpiScale);
        }

        Button MakeButton(string text) {
            var button = new Button {
                Text      = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = FieldColor,
                ForeColor = Color.White
            };
            button.FlatAppearance.BorderColor        = BorderColor;
            button.FlatAppearance.MouseOverBackColor = HoverColor;
            button.FlatAppearance.MouseDownBackColor = BorderColor;
            return button;
        }

        // Text box for a whole number of up to three digits.
        TextBox MakeNumberBox(int value) {
            var box = new TextBox {
                Text        = value.ToString(),
                MaxLength   = 3,
                TextAlign   = HorizontalAlignment.Center,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor   = FieldColor,
                ForeColor   = Color.White
            };
            box.KeyPress    += (s, e) => { e.Handled = !char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar); };
            box.TextChanged += (s, e) => ShowStatus("");
            return box;
        }

        HotkeyBox MakeHotkeyBox(uint modifiers, Keys key) {
            var box = new HotkeyBox();
            box.SetHotkey(modifiers, key);
            box.HotkeyChanged += (s, e) => ShowStatus("");
            return box;
        }

        static bool TryReadNumber(TextBox box, int min, int max, out int number) {
            return int.TryParse(box.Text.Trim(), out number) && number >= min && number <= max;
        }

        LevelRow AddRow(int percent, uint modifiers, Keys key) {
            var row = new LevelRow();
            row.Percent     = MakeNumberBox(percent);
            row.PercentSign = new Label { Text = "%", ForeColor = DimColor };
            row.Hotkey      = MakeHotkeyBox(modifiers, key);

            row.Remove = MakeButton("\u00D7");
            row.Remove.Font   = new Font("Segoe UI", 11f);
            row.Remove.Click += (s, e) => RemoveRow(row);

            rows.Add(row);
            Controls.AddRange(new Control[] { row.Percent, row.PercentSign, row.Hotkey, row.Remove });
            return row;
        }

        void RemoveRow(LevelRow row) {
            rows.Remove(row);
            foreach (Control control in new Control[] { row.Percent, row.PercentSign, row.Hotkey, row.Remove }) {
                Controls.Remove(control);
                control.Dispose();
            }
            statusLabel.Text = "";
            Relayout();
        }

        // Sizes a label to its text, wrapping at maxWidth; returns the label's bottom edge.
        static int Place(Label label, int x, int y, int maxWidth) {
            Size size = label.GetPreferredSize(new Size(maxWidth, 0));
            label.SetBounds(x, y, Math.Min(size.Width, maxWidth), size.Height);
            return y + size.Height;
        }

        // Puts a label at its natural size, vertically centred on a row of the given height.
        static void PlaceCentered(Label label, int x, int rowTop, int rowHeight) {
            Size size = label.GetPreferredSize(Size.Empty);
            label.SetBounds(x, rowTop + (rowHeight - size.Height) / 2, size.Width, size.Height);
        }

        // Positions everything; the window grows and shrinks with the number of level rows.
        void Relayout() {
            int margin      = S(16);
            int leftWidth   = S(308);
            int rightLeft   = margin + leftWidth + S(33);
            int rightWidth  = S(284);
            int clientWidth = rightLeft + rightWidth + margin;
            int rowHeight   = stepSizeBox.PreferredHeight;
            int tabIndex    = 0;

            SuspendLayout();

            // ---- left column: levels ----
            int hotkeyLeft = S(92);
            int y = Place(titleLabel, margin, S(14), leftWidth) + S(4);
            y = Place(hintLabel, margin, y, leftWidth) + S(14);

            Place(shortcutHeader, hotkeyLeft, y, leftWidth);
            y = Place(levelHeader, margin, y, leftWidth) + S(5);

            foreach (LevelRow row in rows) {
                row.Percent.SetBounds(margin, y, S(44), rowHeight);
                PlaceCentered(row.PercentSign, row.Percent.Right + S(3), y, rowHeight);
                row.Remove.SetBounds(margin + leftWidth - S(28), y, S(28), rowHeight);
                row.Hotkey.SetBounds(hotkeyLeft, y, row.Remove.Left - S(8) - hotkeyLeft, rowHeight);

                row.Percent.TabIndex = tabIndex++;
                row.Hotkey.TabIndex  = tabIndex++;
                row.Remove.TabIndex  = tabIndex++;
                y += rowHeight + S(8);
            }

            emptyLabel.Visible = rows.Count == 0;
            if (rows.Count == 0)
                y = Place(emptyLabel, margin, y + S(2), leftWidth) + S(10);

            addButton.SetBounds(margin, y + S(2), S(104), S(28));
            addButton.TabIndex = tabIndex++;

            levelButtonsCheck.SetBounds(margin, addButton.Bottom + S(14), leftWidth, S(22));
            levelButtonsCheck.TabIndex = tabIndex++;
            int leftBottom = levelButtonsCheck.Bottom;

            // ---- right column: step shortcuts ----
            int fieldLeft = rightLeft + S(84);
            y = Place(stepTitle, rightLeft, S(14), rightWidth) + S(4);
            y = Place(stepHintLabel, rightLeft, y, rightWidth) + S(14);

            Place(stepShortcutHeader, fieldLeft, y, rightWidth);
            y = Place(actionHeader, rightLeft, y, rightWidth) + S(5);

            PlaceCentered(stepUpLabel, rightLeft, y, rowHeight);
            stepUpBox.SetBounds(fieldLeft, y, rightLeft + rightWidth - fieldLeft, rowHeight);
            y += rowHeight + S(8);

            PlaceCentered(stepDownLabel, rightLeft, y, rowHeight);
            stepDownBox.SetBounds(fieldLeft, y, rightLeft + rightWidth - fieldLeft, rowHeight);
            y += rowHeight + S(20); // wider gap: the step size is not a shortcut

            PlaceCentered(stepSizeLabel, rightLeft, y, rowHeight);
            stepSizeBox.SetBounds(fieldLeft, y, S(44), rowHeight);
            PlaceCentered(stepSizeSign, stepSizeBox.Right + S(3), y, rowHeight);
            y += rowHeight + S(14);

            stepButtonsCheck.SetBounds(rightLeft, y, rightWidth, S(22));
            y += S(22) + S(20);

            stepUpBox.TabIndex        = tabIndex++;
            stepDownBox.TabIndex      = tabIndex++;
            stepSizeBox.TabIndex      = tabIndex++;
            stepButtonsCheck.TabIndex = tabIndex++;

            // ---- right column: other options ----
            y = Place(optionsTitle, rightLeft, y, rightWidth) + S(8);
            foreach (DarkCheckBox check in new DarkCheckBox[] { sliderCheck, indicatorCheck, startupCheck }) {
                check.SetBounds(rightLeft, y, rightWidth, S(22));
                check.TabIndex = tabIndex++;
                y += S(27);
            }
            int rightBottom = y - S(5);

            // ---- bottom: status and buttons ----
            int columnsBottom = Math.Max(leftBottom, rightBottom);
            divider = new Rectangle(margin + leftWidth + S(16), S(18), Math.Max(1, S(1)), columnsBottom - S(18));

            y = columnsBottom + S(18);
            statusLabel.Visible = statusLabel.Text.Length > 0;
            if (statusLabel.Visible)
                y = Place(statusLabel, margin, y, clientWidth - 2 * margin) + S(12);

            cancelButton.SetBounds(clientWidth - margin - S(84), y, S(84), S(28));
            saveButton.SetBounds(cancelButton.Left - S(8) - S(84), y, S(84), S(28));
            saveButton.TabIndex   = tabIndex++;
            cancelButton.TabIndex = tabIndex++;

            ClientSize = new Size(clientWidth, cancelButton.Bottom + margin);
            ResumeLayout();

            // Repaint the child controls too, not just the window. Windows moves a control by copying
            // its pixels instead of repainting it, and with the window resized in the same pass that
            // copy sometimes goes missing, leaving the moved buttons blank or cut off until hovered.
            Invalidate(true);
        }

        void ShowStatus(string text) {
            if (statusLabel.Text == text) return;
            statusLabel.Text = text;
            Relayout();
        }

        // Reports a shortcut that an earlier box already uses; otherwise remembers it.
        bool IsDuplicate(HotkeyBox box, List<string> used) {
            if (box.Key == Keys.None) return false;

            string text = HotkeyToText(box.Modifiers, box.Key);
            if (used.Contains(text)) {
                ShowStatus(text + " is assigned more than once.");
                box.Focus();
                return true;
            }
            used.Add(text);
            return false;
        }

        void Save() {
            var edited = new AppSettings();
            var used   = new List<string>();

            foreach (LevelRow row in rows) {
                int percent;
                if (!TryReadNumber(row.Percent, 0, 100, out percent)) {
                    ShowStatus("Each level must be a number from 0 to 100.");
                    row.Percent.Focus();
                    row.Percent.SelectAll();
                    return;
                }
                if (IsDuplicate(row.Hotkey, used)) return;

                edited.Levels.Add(new BrightnessLevel { Percent = percent, Modifiers = row.Hotkey.Modifiers, Key = row.Hotkey.Key });
            }

            if (!TryReadNumber(stepSizeBox, 1, 100, out edited.StepPercent)) {
                ShowStatus("The step size must be a number from 1 to 100.");
                stepSizeBox.Focus();
                stepSizeBox.SelectAll();
                return;
            }
            if (IsDuplicate(stepUpBox, used) || IsDuplicate(stepDownBox, used)) return;

            edited.StepUpModifiers   = stepUpBox.Modifiers;
            edited.StepUpKey         = stepUpBox.Key;
            edited.StepDownModifiers = stepDownBox.Modifiers;
            edited.StepDownKey       = stepDownBox.Key;
            edited.StartWithWindows  = startupCheck.Checked;
            edited.ShowSlider        = sliderCheck.Checked;
            edited.ShowLevelButtons  = levelButtonsCheck.Checked;
            edited.ShowStepButtons   = stepButtonsCheck.Checked;
            edited.ShowIndicator     = indicatorCheck.Checked;

            string error = applySettings(edited);
            if (error != null) {
                ShowStatus(error);
                return;
            }
            Close();
        }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            using (var brush = new SolidBrush(DividerColor))
                e.Graphics.FillRectangle(brush, divider);
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            // Dark title bar (Windows 10 20H1+ / Windows 11); ignored where unsupported.
            try {
                int enabled = 1;
                DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref enabled, sizeof(int));
            }
            catch {}
        }

        protected override void WndProc(ref Message m) {
            // Releasing Alt after capturing an Alt+key shortcut would put the window into menu mode
            // and swallow the next key press, so ignore that request.
            if (m.Msg == WM_SYSCOMMAND && ((int)(m.WParam.ToInt64() & 0xFFF0)) == SC_KEYMENU && m.LParam == IntPtr.Zero)
                return;
            base.WndProc(ref m);
        }

        // Focusable box that records the key combination pressed while it has focus.
        class HotkeyBox : Control {
            public uint Modifiers;
            public Keys Key = Keys.None;
            public event EventHandler HotkeyChanged;

            public HotkeyBox() {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                       | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
                TabStop = true;
                Cursor  = Cursors.Hand;
            }

            public void SetHotkey(uint modifiers, Keys key) {
                Modifiers = modifiers;
                Key = key;
                Invalidate();
                if (HotkeyChanged != null)
                    HotkeyChanged(this, EventArgs.Empty);
            }

            protected override void OnMouseDown(MouseEventArgs e) {
                base.OnMouseDown(e);
                Focus();
            }

            protected override void OnGotFocus(EventArgs e) {
                base.OnGotFocus(e);
                Invalidate();
            }

            protected override void OnLostFocus(EventArgs e) {
                base.OnLostFocus(e);
                Invalidate();
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
                Keys key = keyData & Keys.KeyCode;
                if (IsModifierKey(key))
                    return base.ProcessCmdKey(ref msg, keyData);

                uint modifiers = 0;
                if ((keyData & Keys.Control) != 0) modifiers |= MOD_CONTROL;
                if ((keyData & Keys.Alt)     != 0) modifiers |= MOD_ALT;
                if ((keyData & Keys.Shift)   != 0) modifiers |= MOD_SHIFT;
                if (GetKeyState((int)Keys.LWin) < 0 || GetKeyState((int)Keys.RWin) < 0) modifiers |= MOD_WIN;

                if ((modifiers & (MOD_CONTROL | MOD_ALT | MOD_WIN)) == 0) {
                    if (modifiers == 0 && (key == Keys.Back || key == Keys.Delete)) {
                        SetHotkey(0, Keys.None);
                        return true;
                    }
                    // Without Ctrl, Alt or Win only function keys are usable as global shortcuts;
                    // everything else (Tab, Enter, Esc, typing) keeps its normal meaning.
                    if (key < Keys.F1 || key > Keys.F24)
                        return base.ProcessCmdKey(ref msg, keyData);
                }

                if (modifiers == MOD_ALT && key == Keys.F4) // leave Alt+F4 for closing the window
                    return base.ProcessCmdKey(ref msg, keyData);

                SetHotkey(modifiers, key);
                return true;
            }

            protected override void OnPaint(PaintEventArgs e) {
                string text;
                Color  color;
                if (Key != Keys.None) { text = HotkeyToText(Modifiers, Key); color = Color.White; }
                else if (Focused)     { text = "Press a shortcut\u2026";          color = DimColor;    }
                else                  { text = "None";                       color = DimColor;    }

                e.Graphics.Clear(FieldColor);
                TextRenderer.DrawText(e.Graphics, text, Font, ClientRectangle, color,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

                using (var pen = new Pen(Focused ? AccentColor : BorderColor))
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
        }

        // Check box drawn to match the dark window; toggles on click or Space.
        class DarkCheckBox : Control {
            bool isChecked;

            public DarkCheckBox() {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                       | ControlStyles.Selectable | ControlStyles.ResizeRedraw | ControlStyles.StandardClick, true);
                SetStyle(ControlStyles.StandardDoubleClick, false); // so a quick second click toggles again
                TabStop = true;
            }

            public bool Checked {
                get { return isChecked; }
                set {
                    if (isChecked == value) return;
                    isChecked = value;
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e) {
                base.OnMouseDown(e);
                Focus();
            }

            protected override void OnClick(EventArgs e) {
                base.OnClick(e);
                Checked = !Checked;
            }

            protected override void OnKeyDown(KeyEventArgs e) {
                base.OnKeyDown(e);
                if (e.KeyCode == Keys.Space) {
                    Checked = !Checked;
                    e.Handled = true;
                }
            }

            protected override void OnGotFocus(EventArgs e) {
                base.OnGotFocus(e);
                Invalidate();
            }

            protected override void OnLostFocus(EventArgs e) {
                base.OnLostFocus(e);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e) {
                Graphics g = e.Graphics;
                g.Clear(BackColor);

                int box = Math.Min(Height - 2, Font.Height);
                int top = (Height - box) / 2;

                using (var fill = new SolidBrush(isChecked ? AccentColor : FieldColor))
                    g.FillRectangle(fill, 0, top, box, box);
                using (var pen = new Pen(Focused ? Color.White : (isChecked ? AccentColor : BorderColor)))
                    g.DrawRectangle(pen, 0, top, box - 1, box - 1);

                if (isChecked) {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var pen = new Pen(Color.Black, Math.Max(1.6f, box / 9f))) {
                        g.DrawLines(pen, new PointF[] {
                            new PointF(box * 0.24f, top + box * 0.52f),
                            new PointF(box * 0.43f, top + box * 0.70f),
                            new PointF(box * 0.77f, top + box * 0.31f)
                        });
                    }
                    g.SmoothingMode = SmoothingMode.Default;
                }

                int textLeft = box + (int)(box * 0.45f);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(textLeft, 0, Width - textLeft, Height), ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
        }
    }

    // ===================== On-screen level indicator =====================
    // Small flyout shown briefly when a shortcut changes the brightness. It never takes focus and
    // lets mouse clicks pass through. Self-contained: only ShowIndicator() and the option use it.
    class LevelIndicator : Form {
        const int WS_EX_TOPMOST     = 0x00000008;
        const int WS_EX_TRANSPARENT = 0x00000020;
        const int WS_EX_TOOLWINDOW  = 0x00000080;
        const int WS_EX_NOACTIVATE  = 0x08000000;

        const int    HOLD_MS     = 1100;  // fully visible for this long, then fades out
        const double MAX_OPACITY = 0.96;  // below 1 keeps the window layered, which click-through needs

        Timer  timer;
        Font   iconFont, textFont;
        string iconGlyph;
        int    percent;
        int    fadeAt; // Environment.TickCount at which the fade-out starts
        float  dpiScale = 1f;

        public LevelIndicator() {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition   = FormStartPosition.Manual;
            ShowInTaskbar   = false;
            BackColor       = Color.FromArgb(44, 44, 44);
            DoubleBuffered  = true;
            Opacity         = MAX_OPACITY;

            using (var g = Graphics.FromHwnd(IntPtr.Zero)) { dpiScale = g.DpiX / 96f; }
            Size = new Size((int)(236 * dpiScale), (int)(48 * dpiScale));

            // Brightness glyph from the icon font that ships with Windows 10/11, else the Unicode sun.
            iconFont  = new Font("Segoe MDL2 Assets", 12f);
            iconGlyph = ((char)0xE706).ToString();
            if (iconFont.Name != "Segoe MDL2 Assets") {
                iconFont.Dispose();
                iconFont  = new Font("Segoe UI Symbol", 12f);
                iconGlyph = ((char)0x2600).ToString();
            }
            textFont = new Font("Segoe UI Semibold", 10.5f);

            timer = new Timer { Interval = 30 };
            timer.Tick += (s, e) => {
                if (unchecked(Environment.TickCount - fadeAt) < 0) return; // still holding
                if (Opacity > 0.2) {
                    Opacity -= 0.16;
                    return;
                }
                timer.Stop();
                Hide();
            };
        }

        protected override bool ShowWithoutActivation {
            get { return true; }
        }

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            // Rounded corners on Windows 11; ignored elsewhere.
            try {
                int round = 2;
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            }
            catch {}
        }

        // Shows the indicator (or refreshes it if already visible) near the bottom of the screen the mouse is on.
        public void ShowLevel(int newPercent) {
            percent = Math.Max(0, Math.Min(100, newPercent));
            fadeAt  = unchecked(Environment.TickCount + HOLD_MS);

            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - (int)(40 * dpiScale));
            Opacity  = MAX_OPACITY;

            if (!Visible) Show();
            Invalidate();
            timer.Start();
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            float d = dpiScale;
            TextFormatFlags centered = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

            var iconRect = new Rectangle((int)(14*d), 0, (int)(24*d), Height);
            TextRenderer.DrawText(g, iconGlyph, iconFont, iconRect, Color.White, centered | TextFormatFlags.HorizontalCenter);

            var textRect = new Rectangle(Width - (int)(14*d) - (int)(44*d), 0, (int)(44*d), Height);
            TextRenderer.DrawText(g, percent + "%", textFont, textRect, Color.White, centered | TextFormatFlags.Right);

            int trackLeft   = iconRect.Right + (int)(10*d);
            int trackWidth  = textRect.Left - (int)(6*d) - trackLeft;
            int trackHeight = Math.Max(4, (int)(4*d));
            int trackTop    = (Height - trackHeight) / 2;

            using (var track = new SolidBrush(Color.FromArgb(95, 95, 95)))
                g.FillRectangle(track, trackLeft, trackTop, trackWidth, trackHeight);
            using (var fill = new SolidBrush(Color.FromArgb(96, 205, 255)))
                g.FillRectangle(fill, trackLeft, trackTop, trackWidth * percent / 100, trackHeight);

            using (var pen = new Pen(Color.FromArgb(70, 70, 70)))
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }

    // ===================== Entry point =====================
    [STAThread]
    static void Main() {
        // Only one instance per signed-in user, wherever the exe is started from; a second launch
        // exits right away. The mutex is held until this process ends.
        bool isFirstInstance;
        using (new System.Threading.Mutex(true, @"Local\SDRContentBrightnessTray.SingleInstance", out isFirstInstance)) {
            if (!isFirstInstance) return;

            // Enable per-monitor DPI awareness so the tray icon isn't bitmap-scaled
            try { SetProcessDpiAwareness(2); }          // 2 = Per-Monitor DPI Aware
            catch { try { SetProcessDPIAware(); } catch {} }  // fallback for older Windows

            Application.EnableVisualStyles();
            Application.Run(new SDRContentBrightnessTray());
        }
    }
}