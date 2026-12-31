# 在新目录准备公开源码

**原仓及其历史永久留在本机。** 本机专用的桌面角色扩展及其代码、图像和设置不得进入 GitHub 或任何公开包。请勿推送原仓、复制整个工作树、上传本机编译目录或直接分发 Git 归档。历史提交也含本机实现。只有经下列流程导出的独立快照才适合进一步复核。

在原仓库根目录运行下面的命令，选择一个尚不存在的同级目录。

```powershell
$ErrorActionPreference = 'Stop'
$dest = Join-Path (Split-Path -Parent $PWD.Path) 'ChengShell-public'
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\export-public.ps1 -OutDir $dest
if ($LASTEXITCODE -ne 0) { throw 'Export failed' }
if (Test-Path -LiteralPath "$dest\.git") { throw 'Unexpected Git metadata' }
```

## 核对导出边界

审计、导出和打包使用同一份内存快照。脚本枚举 Git 索引和未忽略的新文件，检查磁盘上的当前内容。输出目录必须是新目录。写出前会剥离声明的本机内容，写出后逐项复查文件名、内容和哈希。额外敏感词可在原仓库 `.local/private-terms.txt` 逐行添加。审计中的 0 违规指公开快照，原仓仍有本机实现。

- 本机 `.gitattributes` 每行精确声明一个受限文件。`export-ignore` 会从 Git 归档整份移除这些文件，归档可能无法构建。`cs-local` 表示整个文件留在本机，`cs-local=N` 表示混合文件应有 N 段本机内容。
- 混合源码用 `local` 起止注释成对划界。新增调用时同步更新段数。不得嵌套、跨文件或标记无关代码。控制中心的备用公开安全策略只能收紧资源来源。缺失文件、遗漏标记、数量不符或独立复审仍检出本机内容时停止导出。
- 新增网页资源、插件文件或替换预览图前，先检查来源和图像内容，再更新 `scripts/public-files.ps1` 的允许清单或图像哈希。请勿把本机实拍当作公开预览图。自动检查无法判断任意像素或自然语言里的隐私。
- 在干净快照中复跑 `build.ps1` 和 `node tests/ui.mjs`。公开控制中心应为四页。未初始化 Git 时请先审计，再构建，以免把构建产物当成新源码。

## 只在新目录初始化

以下是维护者可选的手动操作。先检查新目录清单，确保工作树没有混入个人文件。禁用旧 Git 环境覆盖，用项目公开署名及 GitHub 设置页提供的 noreply 邮箱，检查身份后再创建首个提交。

```powershell
Set-Location -LiteralPath $dest
if ((Test-Path .git) -or $env:GIT_DIR -or $env:GIT_WORK_TREE -or $env:GIT_INDEX_FILE) { throw 'Not isolated' }
git init -b main
if ($LASTEXITCODE) { throw 'Git init failed' }
git config --local user.name 'ChengShell Contributors'
git config --local user.email (Read-Host 'Public GitHub noreply address')
git var GIT_AUTHOR_IDENT
git var GIT_COMMITTER_IDENT
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\audit-public.ps1
if ($LASTEXITCODE) { throw 'Audit failed' }
git add --all
git diff --cached --stat
git remote -v
```

复核署名、暂存区和空远端后，在**新仓库**按常规流程建立根提交。首次上传前，`git rev-list --all --count` 应为 1，`git log --all --format=fuller` 应只有公开信息。使用全新的空远端，只发布新仓库的 main。不要镜像、关联或合并旧仓库。维护者未确认前不要上传。

## 便携版

在检出的新仓库中，安装 x64 .NET 8 SDK，再执行 `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-release.ps1`。脚本从已审快照重新编译 Host 和 Watchdog，入包前和解压后复核网页资源哈希、运行时文件类型、托管程序集标识与字符串，并验证三个入口。只将 `release/` 中的 ZIP 和 `SHA256SUMS.txt` 作为附件。不要上传工作目录。

```powershell
$zip = '.\release\ChengShell-v0.1.0-win-x64.zip'
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash
if ($hash -ne (Get-Content .\release\SHA256SUMS.txt).Split(' ')[0]) { throw 'Hash mismatch' }
```

MIT 适用于本项目代码。依赖保留各自条款，分发前核对发布目录的 `notices/` 和所有第三方包的授权。哈希用于比对下载内容，不能替代发行者签名。
