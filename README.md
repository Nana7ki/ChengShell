<div align="center">

# 清澄桌面 · ChengShell

**把任务栏藏起来，把常用的东西留在手边。**

<img src="docs/assets/badges.svg" width="650" alt="Windows 11 x64 · .NET 8 · WPF + WebView2 · MIT License · Zero Telemetry">

[B站实机演示](https://www.bilibili.com/video/BV1bG2UzHEzk)　·　[下载便携版](../../releases/latest)　·　[三步上手](#三步上手)　·　[开发插件](plugins/README.md)　·　[English](README.en.md)

</div>

![日落深色桌面，微信通知在灵动岛展开，鼠标经过的 Dock 图标放大](docs/assets/dark.png)

> **想先看 60 Hz 鱼眼 Dock、微信灵动岛与启动台实机动效？** 直接看 [B站实机演示视频（BV1bG2UzHEzk）](https://www.bilibili.com/video/BV1bG2UzHEzk)。

**任务栏不在，托盘去哪了？** 点右上角的小箭头。常驻图标和溢出图标分别在「任务栏」「隐藏」两页。点开微信，回一条消息，再按 `Alt + Space`，回到刚才编辑的文档。

## 三步上手

1. **下载**　Windows 11 x64，建议系统版本 22621 或更新。到 [Releases](../../releases/latest) 的 Assets 选 `ChengShell-v0.1.0-win-x64.zip`。已含 .NET 8，请保留系统 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
2. **解压**　将整个 ZIP 解到自己有写权限的新文件夹。先记住 **`Ctrl + Alt + R`** 和同目录的 `一键还原原生桌面.cmd`。首次运行默认隐藏原任务栏和桌面图标。
3. **双击**　运行 `无黑框启动.vbs`。若系统禁用 VBScript，改用 `启动清澄桌面.cmd`。按 `Alt + C` 打开控制中心，可在「系统」页切回共存。

> **随时退出**　按 `Ctrl + Alt + R` 请求独立看门狗退出并还原任务栏、工作区和桌面图标。握手或紧急热键注册失败时保留任务栏。恢复耗时取决于系统响应。你主动更换的壁纸、音量、输出设备和亮度会保留。

## 从一张壁纸，到一个工作区

| 在哪里 | 试试这个动作 |
| --- | --- |
| 液态玻璃 | 换张壁纸，取色引擎重新计算强调色与对比度。深浅双模搭配原生模糊、边缘高光和纹理。 |
| 鱼眼 Dock | 在 60 Hz 屏幕上划过图标，弹簧动画跟随刷新节奏。拖入应用固定，悬停预览同组窗口。 |
| 灵动岛 | 悬停暂停，滚轮切消息。QQ、微信关窗留托盘后可尝试直达，确认切到前台再消未读。 |
| 原生托盘 | 常驻与溢出两组都能访问。首次为空可点「展开系统隐藏图标」。可见项和右键能力取决于 Explorer 与应用。 |
| 控制中心 | `Alt + C` 管 Wi-Fi、蓝牙、声音和亮度。按来源选择「提醒 / 仅未读 / 屏蔽」。 |
| 启动台 | `Alt + Space` →「自定义首页」，最多放 12 个常用项。搜拼音、算式或窗口标题，Tab 切换窗口与目录。 |
| 桌面组件 | 拖文件夹到快捷启动构建工作区。时钟与专注、黑胶媒体、系统脉动和可选额度卡共五个插件。 |

![晨光浅色桌面，自定义启动台包含六个快捷入口、窗口与工作目录](docs/assets/light.png)

*以上为无头 Edge 加载项目页面的合成预览。壁纸、图标、消息、曲目、额度和读数均为示例。实际玻璃效果与帧率受显卡、系统和缩放影响。*

## 本地边界

- ChengShell 不安装系统服务、不注入开机启动、不直接写注册表，不收集使用遥测。网页资源本地加载，无运行时 CDN。Watchdog 随桌面壳运行。切换系统设置由 Windows 自行持久化。
- 为显示通知和切换窗口，会在本机读取窗口标题、托盘、可用的 Windows 通知与受支持的本地会话事件。设置、最近使用、缓存和自检截图留在 `data/`，请勿上传该目录。可选外部额度源可能联网，默认未接入。
- 布局以主屏为准。目标平台为 Windows 11 x64。不同版本的 Explorer、无线权限、全屏程序与快捷键冲突可能影响体验。[排错及完整还原说明](docs/TROUBLESHOOTING.md)

## 从源码运行

安装 x64 .NET 8 SDK（含桌面运行时），在仓库根目录使用 Windows PowerShell。首次还原依赖需访问 NuGet。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
& '.\启动清澄桌面.cmd' --validate
& '.\一键还原原生桌面.cmd' --validate
```

验证后双击启动。可选界面测试使用 Node 24+ 与 Edge，运行 `node tests/ui.mjs --previews`。打包用 `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-release.ps1`。

从[插件示例](plugins/README.md)挑一张卡片，改清单，再在启动台输入 `reload`。欢迎提交最小复现或插件提案。反馈前请遮挡账号、标题和设备名。

[架构与额度接入](docs/ARCHITECTURE.md) · [安全导出](docs/PUBLISHING.md) · [MIT License](LICENSE)
