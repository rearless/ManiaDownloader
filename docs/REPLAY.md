# osu!mania 回放如何变成视频

[回放窗口](replay.png) · [小窗口](replay-small.png) · [返回使用说明](../README.md)

## 从按键到画面

`.osr` 保存玩家的操作和成绩。落下来的音符、长条的位置和需要播放的音频来自另一份文件，也就是录制时使用的谱面。举例来说，4K 回放里的一帧 `17|5|0|0` 表示从上一帧向前走 17 毫秒，此刻的按键状态是二进制 `0101`，即第 1 和第 3 列按下。接下来如果状态变成 `4`，就只剩第 3 列。比较相邻两帧即可还原按下和释放。

原项目 [mania-replay-renderer](https://github.com/AquaStoneLZS/mania-replay-renderer/tree/8402df24c0438ef0b68d0f98fd942e35b2809a41) 用 Tauri 提供界面，用 Rust 解析文件、计算判定并绘制画面。它可以按 stable V1、V2 或 lazer 规则重算成绩，通过 CPU 或 GPU 绘制预览和成片，再交给 FFmpeg 编码。分工详见[架构](https://github.com/AquaStoneLZS/mania-replay-renderer/blob/8402df24c0438ef0b68d0f98fd942e35b2809a41/docs/dev/architecture.md)、[回放解析](https://github.com/AquaStoneLZS/mania-replay-renderer/blob/8402df24c0438ef0b68d0f98fd942e35b2809a41/src-tauri/src/osr.rs)和[判定规则](https://github.com/AquaStoneLZS/mania-replay-renderer/blob/8402df24c0438ef0b68d0f98fd942e35b2809a41/docs/dev/judging.md)。

本项目将回放功能直接写进 C# 和 WPF，使用原有的本地谱库、谱面分析器和窗口控件。运行时不需要启动游戏或另一个渲染器。

| 环节 | 实现位置 | 做了什么 |
|---|---|---|
| 索引 | `src/Core/Library.cs`、`Analysis.cs` | 扫描文件名为哈希的 lazer 文件以及已配置目录中的 .osr、.osu、.osz。原有 SHA-256 继续用于本地识别，另存原始谱面字节的 MD5。相同难度 ID 的不同版本也各自保留。 |
| 解码 | `src/Core/Replay/Osr.cs` | 读取成绩头、LZMA 帧和可选的 lazer 扩展 JSON。累加帧时间差，从第二个字段读取列状态，跳过随机种子标记。遇到时间回退时，用后一次输入覆盖重叠段并提示。 |
| 配对 | `ReplaySource.cs` | 重新核对谱面 MD5。谱包仅临时提取对应音频，普通谱面查找同目录音频，lazer 从 client.realm 的临时只读副本查找同谱包的音频哈希。 |
| 时间轴 | `ReplayTimeline.cs` | 处理列映射和按键状态，计算每列的按下与释放时刻。按 BPM 和继承时间点分段计算滚动距离。二分查找当前按键和可见物件，允许直接跳转到任意时刻。 |
| 绘制 | `ReplayCanvas.cs` | 用 SkiaSharp 绘制键道、长条、按键灯、成绩、偏差和音符密度。窗口和 MP4 都调用同一个 Draw 方法。 |
| 播放与导出 | `src/UI/ReplayPage.cs`、`ReplayVideo.cs` | WPF 显示预览。FFmpeg 先按同一时间轴准备 PCM 音频，再接收逐帧画面并编码 H.264 和 AAC。编码成功后才用临时视频替换目标，取消或失败不会覆盖原文件。 |

## 时间与成绩怎么看

第一个音符前保留 1.4 秒，最后一个音符或长条结束后保留 1.8 秒。第 N 帧的播放时间为 `N × 1000 ÷ 帧率` 毫秒。谱面时刻为起始时刻加播放时间乘倍率。DT 下播放 1 秒对应谱面推进 1.5 秒。音频会按相同倍率变速，原速时跳过变速滤镜。

- 画面上的最终分数、最大连击和六档数量来自回放头。按键亮灭来自输入帧。
- **按下偏差** 是估算值。程序在同列时间窗内匹配按下事件，负数为早按，正数为晚按。长条以头部为参考。估算的未命中与游戏结算中的 MISS 可能不同。
- 自动演示根据音符生成按键，无玩家成绩。手动打开包含多个难度的谱包时可选择难度。

## 支持范围

支持原生 1K 至 16K mania、常用的 DT、NC、HT、DC、Mirror 和有可用种子的 Random。部分改变谱面结构或连续改变倍率的模组无法加载。回放中有视觉模组时仍用内置画面显示。暂不支持标准模式转谱、特殊倒流、完整游戏判定重算、游戏皮肤、背景视频、按键音效和批量导出。使用软件编码，较长的 1080p60 回放可能需要几分钟。

如果只看到部分回放，切换右侧 **仅已配对** 查看全部。相同曲名、难度名或 ID 仍可能对应不同版本。找不到匹配时请补选录制时的谱面。仅有 .osu 且没有配套音频时，可点 **选音频**。音频预览和 MP4 导出需要外部 FFmpeg。程序不会向网络上传回放、谱面或音频。

## 参考与依赖

- [osu! 官方回放格式](https://osu.ppy.sh/wiki/en/Client/File_formats/osr_(file_format)) 和 [mania 按键字段说明](https://github.com/AquaStoneLZS/mania-replay-renderer/blob/8402df24c0438ef0b68d0f98fd942e35b2809a41/docs/dev/pitfalls/01-mania-keymask-in-x.md)。上游项目的 [MIT 许可](licenses/mania-replay-renderer.txt) 随文档附上。本程序未打包上游游戏素材或测试回放。
- LZMA-SDK 22.1.1 使用 [MIT 许可](licenses/LZMA-SDK.txt)。SkiaSharp 3.119.4 使用 [MIT 许可](licenses/SkiaSharp.txt)，另附[第三方声明](licenses/SkiaSharp-third-party.txt)。
- Realm 20.1.0 和 Remotion.Linq 2.2.0 使用 [Apache 2.0 许可](licenses/Apache-2.0.txt)。另附 [MongoDB.Bson 许可](licenses/MongoDB.Bson.md)。
