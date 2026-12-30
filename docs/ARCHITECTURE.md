# 从壁纸到窗口

ChengShell 以普通用户进程运行，Explorer 继续管理原生桌面。各视图共享一个 WebView2 环境，窗口命中区域和模糊区域分开计算。

| 模块 | 输入与职责 |
| --- | --- |
| `ChengShell.Core` | 配置归一化、调色与对比度、搜索排序、通知去重与投递策略、专注计时、插件清单、恢复协议 |
| `ChengShell.Native` | Win32 窗口与图标、UI Automation 托盘、媒体和音频、无线状态、壁纸缩略图、Windows 通知与本地事件 |
| `ChengShell.Host` | WPF 承载顶栏、Dock、组件、控制中心和启动台。校验前端动作，协调系统调用、持久化和守护握手 |
| `ChengShell.Watchdog` | 独立进程持有紧急热键，监视宿主进程和管道心跳，管理工作区、任务栏与图标可见性 |
| `web/` 与 `plugins/` | 本地 HTML、CSS、JS。启动台等可信视图经消息桥调用宿主，第三方 HTML 卡片另走授权接口 |

中文检索使用 [ToolGood.Words.Pinyin](https://github.com/toolgood/ToolGood.Words.Pinyin) 的多音字字典，保留原字符、首字母和全拼匹配。字典之间的个别异读和罕见单位字读法有差异。可直接输入原字符。

## 启动和退出

1. Host 从可执行文件向上查找含 `web/` 的根目录，使用 `data/` 保存配置、WebView2 用户数据及诊断。请勿拆开发布目录。
2. 壁纸缩略采样给出色种，Core 推导玻璃底色、强调色和文字色。宿主发送主题令牌，独立视图用 CSS 与原生模糊层呈现。Dock 由浏览器帧回调驱动，帧率没有固定保证。
3. 视图准备好后，Watchdog 注册 Ctrl + Alt + R，完成管道握手后才允许接管。它保存原始工作区和可见性，处理正常退出、宿主退出及心跳超时。恢复不回滚用户主动调整的系统设置。
4. 原生托盘按 Explorer 暴露的 UI 自动化项分组。只有显式请求才展开溢出区。QQ 和微信优先匹配已有窗口，再尝试托盘、运行程序及已安装入口。

## 数据和权限

- 窗口标题用于本机搜索。启动历史只保留最近 40 个应用目标、次数和时间。自定义首页与工作区会保存路径。专注模式过滤壳内弹窗，系统设置和通知投递是不同层次的开关。
- 普通运行会尝试读取系统通知与支持的 Codex 本地会话增量事件，用于展示完成、待确认或失败提示。通知可能包含敏感文本。录屏用独立演示账户，禁用不需要的来源。屏蔽投递不等于撤销底层读取权限。
- `chengshell.local` 和 `plugins.chengshell.local` 是 WebView2 本地来源。自绘插件位于沙盒 iframe，按清单授权指标、额度摘要和特定动作。热重载会更新授权批次。详见[插件契约](../plugins/README.md)。
- 项目自身无遥测上传。系统组件和可选适配器有各自的行为。不要将未审查的脚本、插件或额度源放入运行目录。

## 可选外部额度源

默认无需 Node。没有可用配置时，额度卡显示「未接入外部额度源」，不读旧额度缓存。要接入已有的兼容源，复制 [JSON 模板](quota-source.example.json) 为 `data/quota-source.json`。`root` 填绝对目录，`node` 可填 Node 可执行文件的绝对路径或留空。Windows JSON 路径可用正斜杠。

| 字段 | 按顺序取值 |
| --- | --- |
| root | `CHENGSHELL_QUOTA_ROOT` → 配置中的 `root`。不得从当前目录自动推测 |
| node | `CHENGSHELL_NODE` → 配置中的 `node` → PATH 的绝对目录中第一个 `node.exe` |

仅当数据目录没有配置文件时，开发环境可以使用忽略的 `.local/quota-source.json`。显式路径无效时暂停接入，修改配置后重启。两个字段独立覆盖。不要在上述文件里放令牌。

外部根目录需提供可由 Node 加载的 `electron/providers` 模块和 `config/providers.json`。模块导出 `adapters` 数组，每项包含 `id`、`name`、异步 `fetchStatus(config, options)`。按 id 读取配置。结果支持 `state`、`primary`（value / unit）、`progress`（0 到 1）、`plan`、`renewal` 和 `details`（label / value）。卡片最多显示四项。

**信任边界**　外部模块以当前用户权限执行，可联网。仅加载自行核验的代码。适配器返回值可能含账户数据，不要把密钥或地址写入展示字段。摘要缓存在 `data/quota-cache.json`。关闭所有额度订阅会取消刷新。切换账户前请退出程序并隔离旧缓存。
