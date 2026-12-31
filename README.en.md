<div align="center">

# ChengShell · 清澄桌面

**Hide the taskbar. Keep the tray, your windows and a way back.**

<img src="docs/assets/badges.svg" width="650" alt="Windows 11 x64 · .NET 8 · WPF + WebView2 · MIT License · Zero Telemetry">

[Video Demo (Bilibili)](https://www.bilibili.com/video/BV1bG2UzHEzk) · [Download](../../releases/latest) · [中文](README.md) · [Plugins](plugins/README.md)

</div>

![Dark desktop with synthetic wallpaper and a notification](docs/assets/dark.png)

> **Watch the 60 Hz fisheye Dock, Dynamic Island, and Launcher in motion:** [Bilibili video demo (BV1bG2UzHEzk)](https://www.bilibili.com/video/BV1bG2UzHEzk).

### Get started

1. On Windows 11 x64 (build 22621 or newer recommended), get `ChengShell-v0.1.0-win-x64.zip` from [Releases](../../releases/latest). .NET 8 is included. Keep [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) installed.
2. Extract everything into a new writable folder. The first launch hides the taskbar and desktop icons by default. Remember **Ctrl + Alt + R**.
3. Double-click `无黑框启动.vbs` or use `启动清澄桌面.cmd` when VBScript is unavailable. The interface is in Chinese.

Use the top-right arrow for both regular and overflow tray icons, including supported QQ and WeChat actions. Explorer and app support vary. **Alt + C** opens wireless, sound and per-source notification controls. **Alt + Space** finds windows, folders and apps, with up to 12 custom home items.

![Light desktop with a customized launcher](docs/assets/light.png)

The wallpaper palette drives light and dark glass. Try the spring-based fisheye Dock, notification island and five widgets. These previews use actual views with synthetic artwork and fixtures in headless Edge. Native blur and frame rate vary.

**Exit and recover** with Ctrl + Alt + R or `一键还原原生桌面.cmd`. A separate watchdog restores the taskbar, desktop icons and work area. Changes you make to wallpaper, brightness or audio persist. Layout targets the primary monitor.

No service installation, startup injection, direct registry writes, runtime CDN or ChengShell telemetry. Window titles, notifications and supported local session events are processed locally. Keep `data/` private. Optional external quota providers can access the network.

### Build and extend

Use the x64 .NET 8 SDK in Windows PowerShell. First restore requires NuGet access.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\audit-public.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-release.ps1
```

Run `node tests/ui.mjs --previews` with Node 24+ and Edge for offline UI tests. Start with a [plugin manifest](plugins/system-vitals/manifest.json), edit its local assets and type `reload` in the launcher. [Architecture](docs/ARCHITECTURE.md) · [Troubleshooting](docs/TROUBLESHOOTING.md) · [MIT](LICENSE)
