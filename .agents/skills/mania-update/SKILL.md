---
name: mania-update
description: 在 ManiaDownloader 项目中更新功能、修复问题、调整版本、验证构建或交付程序时使用。日常更新只做必要验证，用户明确要求打包或发布时才生成对应的压缩包。
---

# ManiaDownloader 更新与交付

## 日常更新

- 原地修改并按需验证，完成后说明改动和验证结果即可。“更新到新版”“修好后测试一下”和上次曾经打包都不代表本次需要压缩包。
- 不额外生成 ZIP、源码快照、带版本号的发布目录或完整备份。不要为日常更新改版本号、打发布标签或触发发布工作流。
- 需要运行默认回归测试时，在项目根目录执行以下命令。测试项目会一并编译主程序，复用常规构建目录。

```powershell
$dotnet = if (Test-Path -LiteralPath '.work/dotnet/dotnet.exe') { './.work/dotnet/dotnet.exe' } else { 'dotnet' }
& $dotnet run --project tests/Tests.csproj -c Release
```

## 按需交付

- 仅需要独立 EXE 或必须验证发布版时，才使用 `./build.ps1`。它会写入 `dist/<版本号>`，完成后不追加打包步骤。
- `./package.ps1` 会同时生成 Windows 运行包和源码包。仅在本次明确需要两种包时使用。只要其中一种时，仅生成所需的那一种。正式发布按 `docs/RELEASE.md` 执行，避免重复在本地打包。
- 保留已有压缩包和历史版本目录。清理旧文件需用户另行明确要求。
