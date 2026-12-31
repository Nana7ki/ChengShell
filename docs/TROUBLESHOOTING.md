# 启动、验证和还原

## 需要马上恢复桌面

1. 按 **Ctrl + Alt + R**。也可以运行同目录的 **一键还原原生桌面.cmd**。看门狗未运行时，脚本会尝试直接显示原生界面，无法从不存在的进程取回旧工作区快照。
2. 若 Explorer 自身失去响应，先保存工作。按 Ctrl + Shift + Esc 打开任务管理器，在「进程」中重新启动 Windows 资源管理器。仍异常时保存后注销再登录。
3. 关闭后再升级或移除程序。解压到新目录试用可隔离旧设置，不要将新包直接覆盖在运行中的目录上。

## 常见现象

| 现象 | 处理 |
| --- | --- |
| VBS 被禁用或被编辑器打开 | 不改系统策略。改用 `启动清澄桌面.cmd`，批处理可能短暂出现控制台。只运行来源和校验值已确认的包。 |
| 找不到 Host 或看门狗 | 确认下载的是 win-x64 ZIP，完整解压且目录可写。不要只运行压缩包内的 exe。 |
| WebView2 初始化失败 | 检查 [Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。自包含指包含 .NET 运行时，系统仍须提供 WebView2。 |
| 任务栏没有隐藏 | 检查看门狗、Ctrl + Alt + R 是否被占用以及「系统」页共存选项。不要强制结束 Explorer 来开启替换。 |
| 快捷键无响应 | 启动台备用 Ctrl + Alt + Space 或 Dock 左端。控制中心备用 Alt + Shift + C、Ctrl + Alt + C 或顶栏右端。 |
| 看不到扩宽按钮 | 仅在接管模式、工作台已开启且常驻、有可排列窗口时可用。遇到遮挡侧栏的向导会暂时让位。 |
| 切换宽度时提示窗口暂不可用 | 先处理组内的模态对话框，再点宽屏按钮。两侧会一起改变宽度。若并排需要的空间过大，可先回到单窗。 |
| 想暂时看桌面 | `Win + D` 会隐藏预览和边缘把手。用工作台里的显示器按钮可以保留返回把手。恢复单个窗口不会强制打开一整组。 |
| 从桌面回来时另一个应用在前 | Windows 可能拒绝更改前台窗口。点顶栏的「回到双窗」或「回到三窗」，也可以点侧栏标题旁的对照图标。应用已经关闭或句柄发生变化时，重新选窗。 |
| 侧栏显示「预览受保护」 | 应用限制了画面访问，或 Windows 未能确认访问权限。仍可点击卡片切换。保护解除后等待新的画面。 |
| 并排没有生效 | 点击主窗再试。组内应用的最小宽高相加超过可用空间时，可改为两窗或换一扇较窄的窗口。固定向导、系统对话框、管理员窗口及置顶工具不参与编排。 |
| 窗口组合入口消失 | 关闭任一成员时会清除组合。应用用相同标题重建了窗口时，也需要重新选窗。 |
| 隐藏托盘为空 | 先点「展开系统隐藏图标」。部分系统语言或应用不提供可访问项、菜单或激活能力。允许共存可保留原生入口。 |
| 无线名称或开关不可用 | 查看 Windows 无线、蓝牙和位置权限，必要时从系统设置管理设备。 |
| 未接入外部额度源 | 独立使用属正常情况。按[接入约定](ARCHITECTURE.md)检查本地文件和环境变量，重启后再试。 |

## 开发机

`build.ps1` 选择 `DOTNET_ROOT_X64`、`DOTNET_ROOT` 或 PATH 中的 `dotnet.exe`，使用常规 NuGet 配置。便携 SDK 可在当前进程设置环境变量，或将自己的设置写入忽略的 `.local/env.ps1`，只运行可信脚本。为方便双击源码入口，也可在 `.local/dotnet-root.txt` 第一行写 SDK 根目录。优先使用进程环境变量。自包含包无需这些配置。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
& '.\启动清澄桌面.cmd' --validate
& '.\一键还原原生桌面.cmd' --validate
cscript.exe //NoLogo '.\无黑框启动.vbs' --validate
```

`--validate` 仅检查入口依赖。开发构建的 Host 依赖 .NET 8 桌面运行时，Watchdog 是自包含单文件。不要与便携包混放。

- `node tests/ui.mjs` 使用 Node 24+ 和无头 Microsoft Edge，仅注入合成消息。可用 `EDGE_PATH` 指定浏览器。加 `--previews` 会重新生成两张 README 预览图。
- 在无旧实例、可短暂显示测试窗口时运行 `& '.\启动清澄桌面.cmd' --check`。该模式显示五个视图并探测本机窗口和渲染，不接管任务栏。退出码 2 为实例冲突，4 为行为或性能检查未通过。`data/check/` 的截图、报告可能含机器信息，请勿公开上传。
- `tests/Recovery.ps1` 和 `--capture-live-desktop` 会操作真实桌面。在独立的验证目录进行，避免影响日常应用。运行还原测试前先关闭其他实例，使用独立目录中的默认配置并留一个普通可调整大小的非提权窗口在主屏前台。
- 例如 `powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Recovery.ps1 -Mode Hotkey -Layout Stage` 会验证四边预留和真实紧急热键。Stage 模式会启动一个不抢焦点的测试窗，记录它在接管前、进入主区、退出后的三次实测边界。需要先运行 `build.ps1` 构建 Release 版 `StageWitness`。另有 Script、Silent、Standalone、Crash、Hang、Guardian、GuardianHang、GuardianFreeze。FullScreen 用于不预留工作台区域的场景。
- 热键测试通过 [SendInput](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-sendinput) 发送按键。日志中的 `hotkeyInput=6/6` 表示 Windows 接受了完整的按下和松开序列，实际还原仍以任务栏、图标、工作区和窗口位置的读回值为准。不完整时保留失败日志，并切回普通非提权应用后复测。不要为了测试提升权限。
- 实机检查还要逐一确认工作区、任务栏和图标可见性，以及用户窗口的焦点和边界。对照组需要验证往返后的窗口身份、上下左右次序、缝隙和原生按钮命中。单看测试报告无法判断触控区域与实拍是否一致。
