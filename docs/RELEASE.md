# 发布 Mania Downloader

[下载最新版](https://github.com/rearless/ManiaDownloader/releases/latest) · [历史版本](https://github.com/rearless/ManiaDownloader/releases) · [查看构建记录](https://github.com/rearless/ManiaDownloader/actions/workflows/release.yml)

## 发布下一个版本

以 `1.10` 为例。在准备好改动后，只需在 [ManiaDownloader.csproj](../src/ManiaDownloader.csproj) 中把 `<Version>` 改为 `<Version>1.10</Version>`。版本号应保留为文本，支持 `1.10`、`1.10.1`、`2.0` 等格式。

把本次功能改动提交到 `main`，然后在项目根目录的 PowerShell 中执行以下命令。如果版本号已和功能改动一起提交，可跳过前两条。

```powershell
git add src/ManiaDownloader.csproj
git commit -m "准备发布 1.10"
$tag = "v$(./version.ps1)"
git tag -a $tag -m "Mania Downloader $tag"
git push --atomic origin main "refs/tags/$tag"
```

推送新标签后，GitHub Actions 会在 Windows 上核对标签和项目版本、运行默认回归测试，生成 Windows x64 运行包和源码包。测试和打包成功后，工作流会创建 GitHub Release，并在说明中附上两个文件的 SHA-256。发布后可在 [Releases](https://github.com/rearless/ManiaDownloader/releases) 查看。已公开的版本请保留原标签和附件，修订时使用新版本号。

## Windows 单文件版

[1.9.1 单文件版](https://github.com/rearless/ManiaDownloader/releases/tag/1.9.1) 使用不带 `v` 前缀的标签，避免触发 ZIP 发布流程。该版本由 `./build.ps1` 构建，发布附件只有 `dist/1.9.1/ManiaDownloader.exe`。下载后可用 `Get-FileHash .\ManiaDownloader.exe -Algorithm SHA256` 核对发布页上的校验值。

## 只验证构建

本地运行 `./package.ps1`。在 GitHub 上进入 [Windows release](https://github.com/rearless/ManiaDownloader/actions/workflows/release.yml)，选择 **Run workflow** 和 `main`。手动运行会生成校验值，跳过发布步骤。推送普通提交也不会发布。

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
