# 发布 Mania Downloader

[下载最新版](https://github.com/rearless/ManiaDownloader/releases/latest) · [历史版本](https://github.com/rearless/ManiaDownloader/releases) · [查看构建记录](https://github.com/rearless/ManiaDownloader/actions/workflows/release.yml)

## 发布 Windows 和源码 ZIP

以 `1.11` 为例。在准备好改动后，只需在 [ManiaDownloader.csproj](../src/ManiaDownloader.csproj) 中把 `<Version>` 改为 `<Version>1.11</Version>`。版本号应保留为文本，支持 `1.10`、`1.10.1`、`2.0` 等格式。

把本次功能改动提交到 `main`，然后在项目根目录的 PowerShell 中执行以下命令。如果版本号已和功能改动一起提交，可跳过前两条。

```powershell
git add src/ManiaDownloader.csproj
git commit -m "准备发布 1.11"
$tag = "v$(./version.ps1)"
git tag -a $tag -m "Mania Downloader $tag"
git push --atomic origin main "refs/tags/$tag"
```

推送新标签后，GitHub Actions 会在 Windows 上核对标签和项目版本、运行默认回归测试，生成 Windows x64 运行包和源码包。测试和打包成功后，工作流会创建 GitHub Release，并在说明中附上两个文件的 SHA-256。发布后可在 [Releases](https://github.com/rearless/ManiaDownloader/releases) 查看。已公开的版本请保留原标签和附件，修订时使用新版本号。

## Windows 单文件版

[1.13 单文件版](https://github.com/rearless/ManiaDownloader/releases/tag/1.13) 沿用 [1.12](https://github.com/rearless/ManiaDownloader/releases/tag/1.12) 的纯数字标签格式。Windows x64 用户只需下载 [ManiaDownloader.exe](https://github.com/rearless/ManiaDownloader/releases/download/1.13/ManiaDownloader.exe)。软件会自动读取更新清单。

1. 递增项目版本，同步更新首页的下载链接和版本说明，提交源码与文档。在干净的工作区执行 `./build.ps1 -PackTest`，核对 `dist/<版本号>/ManiaDownloader.exe` 的产品版本、大小和 SHA-256。
2. 用 `$tag = & ./version.ps1` 取得版本号。按上方的标签和推送命令发布到同一提交，**不要加 v 前缀**。这样不会触发 ZIP 构建。
3. 创建草稿 Release，上传 `ManiaDownloader.exe` 和 `ManiaDownloader-update.json`。清单的 `assets` 数组只列出 EXE，大小以字节为单位，`digest` 为 `sha256:` 加 64 位十六进制校验值。
4. 将 EXE 的 SHA-256 写进发布说明。核对两份附件与本地文件一致后，将正式版设为 Latest。验证首页下载链接，以及 [最新版本接口](https://api.github.com/repos/rearless/ManiaDownloader/releases/latest) 和 [备用清单](https://github.com/rearless/ManiaDownloader/releases/latest/download/ManiaDownloader-update.json) 指向同一份 EXE。

[1.9.1 单文件版](https://github.com/rearless/ManiaDownloader/releases/tag/1.9.1) 使用不带 `v` 前缀的标签，避免触发 ZIP 发布流程。该版本由 `./build.ps1` 构建，发布附件只有 `dist/1.9.1/ManiaDownloader.exe`。下载后可用 `Get-FileHash .\ManiaDownloader.exe -Algorithm SHA256` 核对发布页上的校验值。

## 软件内更新

带有更新入口的 Windows 单文件版和 ZIP 内的 EXE 都会查询本仓库的最新正式版。发布时请用递增的数字版本号，标签可带 `v` 前缀。正式版请标为 Latest，预览版请标为 Pre-release。已发布的 1.9.1 需要用户先手动升级一次。

- 保持附件名为 `ManiaDownloader.exe` 或 `ManiaDownloader-<版本号>-win-x64.zip`。两者都有时优先选择 EXE。ZIP 根目录应只有一个同名的 `ManiaDownloader.exe`。程序只替换 EXE，新功能需要的依赖请继续包含在单文件程序内。
- 更新使用 GitHub 附件的 `digest` 校验 SHA-256，并核对 EXE 的产品名和版本。自动发布会额外上传 `ManiaDownloader-update.json`，供 GitHub API 限流或不可用时读取。它记录同一份 Windows 包的标签、文件名、大小和校验值，用户无需手动下载。手动发布单文件版时也可按工作流格式附上对应 EXE 的清单。
- 新版启动时须保留 `--updated` 启动交接逻辑。旧进程收到新版响应后才会退出并释放单实例锁，未收到响应时会尝试恢复旧程序。

## 只验证构建

日常验证用 `dotnet run --project tests/Tests.csproj -c Release`。需要验证 ZIP 流程时，在 GitHub 上进入 [Windows release](https://github.com/rearless/ManiaDownloader/actions/workflows/release.yml)，选择 **Run workflow** 和 `main`。手动运行会生成校验值，跳过发布步骤。推送普通提交也不会发布。

## 历史版本

最初的 13 个标签按本地归档时间从源码包还原。每个版本附有原始 Windows x64 包和源码包。首版文件名补上了 `1.0`，压缩包内容未改动。

| 版本 | 主要变化 |
| --- | --- |
| [1.9-replay](https://github.com/rearless/ManiaDownloader/releases/tag/v1.9-replay) | 回放预览和 MP4 导出 |
| [1.9-launch](https://github.com/rearless/ManiaDownloader/releases/tag/v1.9-launch) | 启动 osu! lazer |
| [1.9-settings](https://github.com/rearless/ManiaDownloader/releases/tag/v1.9-settings) | 集中管理软件设置 |
| [1.9](https://github.com/rearless/ManiaDownloader/releases/tag/v1.9) | 4K 搜索和练习预设 |
| [1.8](https://github.com/rearless/ManiaDownloader/releases/tag/v1.8) | 连接 osu! 官网账号 |
| [1.7](https://github.com/rearless/ManiaDownloader/releases/tag/v1.7) | 最小化、退出和队列保存 |
| [1.6](https://github.com/rearless/ManiaDownloader/releases/tag/v1.6) | 多源谱包下载 |
| [1.5](https://github.com/rearless/ManiaDownloader/releases/tag/v1.5) | SayoBot 批量下载 |
| [1.4](https://github.com/rearless/ManiaDownloader/releases/tag/v1.4) | 下载队列和 WebDAV |
| [1.3](https://github.com/rearless/ManiaDownloader/releases/tag/v1.3) | 个人实力和成绩 |
| [1.2](https://github.com/rearless/ManiaDownloader/releases/tag/v1.2) | 一键导入全部结果 |
| [1.1](https://github.com/rearless/ManiaDownloader/releases/tag/v1.1) | Mania Tracker 分页 |
| [1.0](https://github.com/rearless/ManiaDownloader/releases/tag/v1.0) | 7K 筛选和本地导入 |
