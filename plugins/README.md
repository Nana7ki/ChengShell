# 清澄桌面插件开发契约 · v1

每个插件占用 `plugins/<id>/` 下的一个目录。把文件保存为 UTF-8，运行中的宿主会在最后一次变更约 300 ms 后重新发现插件。也可以在「控制中心 → 组件」点击「重载插件」，或在启动台搜索 `reload`。这里有两种入口。

| 想做的事 | 选择 | 可直接参考 |
| --- | --- | --- |
| 时钟、媒体、快捷启动、文字卡片、搜索命令 | 声明式 JSON，宿主负责绘制 | [时序](clock-calendar/manifest.json) · [声场](media-vinyl/manifest.json) · [常用](quick-launch/manifest.json) |
| 自绘 SVG、图表、交互式小组件 | `custom_html`，宿主提供沙盒与主题 | [系统脉动清单](system-vitals/manifest.json) · [页面](system-vitals/index.html) · [样式](system-vitals/vitals.css) · [脚本](system-vitals/vitals.js) |

## 五分钟做出第一张实时卡片

**1. 建目录。** 在桌面壳根目录下新建 `plugins/memory-ring/`，放入以下两个文件。无须安装依赖或启动 HTTP 服务。

**2. 保存 `manifest.json`。** 只给系统指标和打开下载目录两项权限。

```json
{
  "id": "memory-ring",
  "name": "内存与下载",
  "version": 1,
  "mode": "custom_html",
  "entry": "index.html",
  "permissions": ["metrics", "open:downloads"],
  "widget": { "kind": "custom_html", "x": 448, "y": 80, "width": 284, "height": 148 }
}
```

**3. 保存 `index.html`。** 宿主会给透明页面提供玻璃底板。示例只使用实时采样值，等待数据时显示破折号。

```html
<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<style>
  body { margin: 24px; color: var(--cs-text); font: 14px "Microsoft YaHei UI", sans-serif }
  output { display: block; font: 600 26px/1.6 "Segoe UI Variable", sans-serif }
  button { padding: 6px 12px; border: 0; border-radius: 10px;
           background: var(--cs-accent); color: var(--cs-ink); cursor: pointer }
</style>
内存占用
<output>—</output>
<button>打开下载</button>
<script>
  window.addEventListener('cs-metrics', ({ detail: { memory } }) => {
    document.querySelector('output').textContent = memory == null ? '—' : memory + '%'
  })
  document.querySelector('button').onclick = () => window.chengWidget.request('open:downloads')
</script>
</html>
```

**4. 验收。** 查看读数，点击按钮，切一次深浅模式，拖动卡片上沿调整位置。删除 `open:downloads` 并保存清单，按钮应失去打开目录的能力。禁用后，卡片和搜索命令一起停用。移走整个示例目录即可卸载。

## 只写 JSON 的插件

将以下内容放进 `plugins/desk-note/manifest.json`。示例注册了文字卡片和一个启动台命令。省略 `mode` 时默认使用 `declarative`。

```json
{
  "id": "desk-note",
  "name": "专注时间",
  "version": 1,
  "permissions": ["commands"],
  "widget": {
    "kind": "text", "text": "把下一件要做的事写在这里。",
    "x": 448, "y": 256, "width": 300, "height": 144
  },
  "commands": [{ "label": "夜间阅读", "action": "dark" }]
}
```

- 声明式插件至少有一张 `widget` 或一条 `commands`。文字卡片的 `text` 必填，按纯文本渲染，其权限可以是空数组。
- `calendar`、`media`、`pins` 卡片需要在 `permissions` 中声明同名权限。它们分别使用宿主日历与节气、系统媒体会话与音频峰值、用户固定的目录与应用。
- `pins` 可以在清单顶层增加 `"shortcuts": [{"label":"下载","target":"downloads"}]`。最多 8 项，中文名称不超过 16 字。目标可选 `explorer`、`desktop`、`downloads`、`documents`。内置快捷启动卡片在常用位置下方独立展示本地工作区，最多 24 项。固定应用仍由 Dock 管理。
- 两种模式都可以用 `commands` 权限注册最多 32 条非空名称的搜索命令。只有用户选择结果时才执行。动作仅限 `dark`、`light`、`control`、`launcher`、`reload`，依次对应深色、浅色、控制中心、启动台、重新加载。

## HTML 沙盒与动作白名单

每个入口以 `https://plugins.chengshell.local/<id>/<entry>` 加载，宿主把该地址作为 `customHtmlUrl` 交给桌面页面。每张卡片使用仅启用脚本的独立沙盒 iframe，页面的来源为不透明来源。请用相对路径引用同目录内的资源。可把样式和脚本拆到 `style.css` 与 `main.js`。

| 授权字符串 | 组件用法与边界 |
| --- | --- |
| `quota`、`quota:refresh` | 前者订阅 `cs-quota`，后者允许用户点击请求刷新。仅授予可信组件，可能包含订阅与余额摘要。 |
| `metrics` | 监听 `window` 的 `cs-metrics` 事件。日常运行约每秒一次，全屏避让期间暂停。 |
| `open:explorer`、`open:desktop`、`open:downloads`、`open:documents` | 在点击回调中调用 `window.chengWidget.request('open:desktop')` 等。每个目标单独授权，交给 Windows 解析已知目录。 |
| `switch:Weixin`、`switch:QQ`、`switch:Antigravity`、`switch:Codex` | 用相同的 `request` 调用，切到宿主已识别的匹配窗口。目标未运行时只给出提示。 |

`window.chengShell.request` 是同一受限接口的别名。动作是单向请求，需当前组件获得焦点且浏览器仍有最近的用户激活。宿主检查来源、当前载入批次、启用状态和精确授权，连续动作间隔至少 650 ms。插件不能传入任意磁盘路径、URL、命令行、PID 或窗口句柄。注册搜索命令不会开放同名脚本动作。

指标事件 `cs-metrics` 的 `event.detail` 只包含下表四项。CPU 和网络速率需要两次采样，缺失值为 `null`。按需保留历史，重载会重建页面。

| 字段 | 含义 |
| --- | --- |
| `cpu` | CPU 忙碌时间占比，0–100，按 Windows 内核、用户和空闲时间差计算 |
| `memory` | 已占用物理内存百分比，0–100 |
| `down`、`up` | 与顶栏共用的在线以太网和无线网卡收发计数差，单位为字节/秒 |

### 主题变量

根元素 `html[data-mode="dark"]` 或 `html[data-mode="light"]` 随控制中心切换。宿主会在组件加载后和每次主题更新时同步根元素的 `--cs-*` 变量。建议用 CSS 引用，脚本在首次加载前不要假定变量已就绪。

| 变量 | 用途 |
| --- | --- |
| `--cs-accent`、`--cs-ink` | 跟随壁纸的强调色以及强调色上的文字 |
| `--cs-base`、`--cs-text`、`--cs-edge` | 玻璃基色、正文色、边缘色 |
| `--cs-opacity` | 经对比度校正的玻璃不透明度，0–1 |
| `--cs-radius`、`--cs-blur` | 圆角和 CSS 模糊半径，含 px |
| `--cs-warm`、`--cs-size` | 暖色系数和 Dock 基准图标大小，后者含 px |

## 目录限制与排错

- `id` 与目录同名，2–48 个小写字母、数字或连字符，首字符为字母。`name` 非空，最多 32 字。`version` 固定为整数 1。`permissions` 必填。清单上限 64 KiB，未知字段、未知动作和非法权限会拒绝该插件。
- 坐标从主屏左上角起算，使用非负逻辑像素。宽 200–550，高 100–420。自定义组件省略整个 `widget` 时使用位置 (464, 96) 和尺寸 320 × 180。顶部 13 px 为拖动区。卡片吸附到 8 px 网格，位置按 id 存在 `data/settings.json`。修改坐标后可用「重置位置」清除已保存的布局。
- `entry` 必须是本插件的相对 `.html` 路径，最多 1 MiB。子目录用 `/` 分隔，每段可使用英文字母、数字、连字符、下划线和内部点号。禁止父目录、绝对路径、反斜杠、编码路径、设备名、数据流、重解析点和多重硬链接。静态资源仅支持 JS、CSS、SVG、PNG、JPG/JPEG、WebP、WOFF2，每个最多 4 MiB。
- 不开放跨插件资源、网络请求、嵌套框架、下载、弹窗和宿主对象。只安装可信来源的代码。脚本仍会消耗本机 CPU 和内存。
- 清单或入口被拒时在「组件」页查看出错目录名。脚本异常、资源加载失败或 8 秒未就绪时，问题卡片显示提示。修正文件并保存，或点击「重载插件」。可按 id 查看 `data/diagnostics.log`，避免在脚本中放入凭据或隐私资料。

## 验证

参见[构建与自检](../docs/TROUBLESHOOTING.md)。自检报告与截图只留在本地。
