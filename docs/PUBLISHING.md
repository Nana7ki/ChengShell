# 在新目录准备公开源码

**只分发当前工作区的已审文件。** 旧仓库中的提交、作者、邮箱、分支、标签、远端和 reflog 不属于新源码。若工作区尚未提交，直接归档 HEAD 会遗漏当前修改。

在原仓库根目录运行下面的命令，选择一个尚不存在的同级目录。

```powershell
$ErrorActionPreference = 'Stop'
$dest = Join-Path (Split-Path -Parent $PWD.Path) 'ChengShell-public'
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\export-public.ps1 -OutDir $dest
if ($LASTEXITCODE -ne 0) { throw 'Export failed' }
if (Test-Path -LiteralPath "$dest\.git") { throw 'Unexpected Git metadata' }
```

导出脚本枚举 Git 索引和未忽略的新文件，读取磁盘上的当前内容，跳过已删除的旧文件。输出必须是全新目录。复制后再检查清单、内容和文件哈希。额外敏感词可在原仓库 `.local/private-terms.txt` 逐行添加。检查覆盖常见凭据、联系方式、绝对盘符、私有目录和预览 PNG 元数据。它不能识别图像像素中的隐私或所有自然语言暗示，发布前仍需逐图复核。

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

在检出的新仓库中，安装 x64 .NET 8 SDK，再执行 `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-release.ps1`。脚本在隔离目录内重新发布 Host 和 Watchdog，复核 ZIP 的全部解压文件以及三个入口。只将 `release/` 中的 ZIP 和 `SHA256SUMS.txt` 作为附件。不要上传工作目录。

```powershell
$zip = '.\release\ChengShell-v0.1.0-win-x64.zip'
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash
if ($hash -ne (Get-Content .\release\SHA256SUMS.txt).Split(' ')[0]) { throw 'Hash mismatch' }
```

MIT 适用于本项目代码。依赖保留各自条款，分发前核对发布目录的 `notices/` 和所有第三方包的授权。哈希用于比对下载内容，不能替代发行者签名。
