# <img src="assets/icon.png" alt="" width="32" align="top"> SDR Content Brightness Tray

Tray helper to change the "SDR content brightness" Windows setting via tray popup or shortcuts. No need to constantly burrow through system settings.

![Popup preview](assets/popup.png)

<img src="assets/settings.png" alt="Settings preview" width="496">

## Getting started

This is a portable app, no installer.

1. Download `SDRContentBrightnessTray.exe` from the latest [release](../../releases) or build it yourself.
2. Place it where you want to keep it.
3. Run it. The icon appears in the system tray.
4. If you want it to run automatically on startup, check the option in app settings.

## Build

```
powershell -ExecutionPolicy Bypass -File Build.ps1
```

This uses the C# compiler that ships with Windows, so no SDK or Visual Studio is needed. The result is placed in `dist\SDRContentBrightnessTray.exe`.

## How it works

The current value is read with the documented `DisplayConfigGetDeviceInfo`. Setting the value is not officialy documented so the helper uses reverse-engineered `DisplayConfigSetDeviceInfo` packet that the Windows slider itself uses, with the undocumented `DwmpSDRToHDRBoost` as a fallback. Because both are undocumented, a Windows update could break the app and the approaches would need an update.

## Remove

1. If "Start with Windows" in the settings is enabled, turn it off. This clears a startup entry from the Windows registry.
2. Right-click the tray icon and choose Exit.
3. Delete the exe and if present the `SDRContentBrightnessTray.settings.ini` file next to it, where settings are kept.
4. Done. The app leaves nothing else behind.


