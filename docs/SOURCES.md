# 数据来源、授权和限制

## 本地播放器与软件更新

- **我的收藏 → 音乐播放器** 从游戏数据目录读取 `client.realm` 的临时只读副本，按收藏夹中的谱面标识找到本机 `files` 下的音频和封面。切换歌单、搜索和播放均在本机完成。软件里的爱心谱面单独保存。
- Windows 单文件版默认在启动时检查一次 GitHub 最新正式版，可在 **软件设置 → 软件更新** 关闭。检查请求带有程序名及版本号，不发送游戏账号信息。程序先读取本仓库的最新发布信息，接口不可用时尝试下载更新清单。只有点 **下载更新** 才会获取程序文件。[更新文件与校验](RELEASE.md#软件内更新)

## PP 图推荐

### 本地推荐

- 使用当前授权账号，读取 [osu! 成绩接口](https://osu.ppy.sh/docs/index.html#usersuseridscorestype) 的 mania best 和 recent（含失败），再从 `me/mania` 读取总 PP 和 4K、7K 分项。官网的 [BP 查询实现](https://github.com/ppy/osu-web/blob/master/app/Models/Traits/UserScoreable.php) 最多提供混合前 200 条。每次最多取 100 条近期记录。按成绩 ID 合并并保留最近 400 条，断开授权后清除个人数据。每分钟检查只在本页首次查询后运行，离开页面即暂停。
- 候选包括同步到的成绩谱面、本地索引、官网 mania 排名谱面搜索每种键数前两页。默认按个人星数附近查找，输入关键词时按选定星数范围查找。仅推荐有排名的原生 4K、7K 难度。官网元数据最多缓存 2,500 张，搜索条件改变或六小时后重新查询。断网时可使用同一账号的缓存，页面标注时间。候选覆盖有限，未下载的谱面也可能缺少键型标签。
- 4K、7K 独立拟合。每个难度取最近一次有效通过，无近期记录时补入该键数的 BP。用星数拟合判定错误率的对数，变速样本按速率平方根粗略调整星数并降低权重。同一键型至少有三张样本才修正预测，少量样本的影响会减弱。相近星数的失败记录影响通过率。通过率和破纪录率是经验估计。
- [mania 官方 PP 计算](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Difficulty/ManiaPerformanceCalculator.cs) 使用 320、300、200、100、50 和 0 判定。按原速星数、物件数和预测判定准确率计算单曲 PP，根据该玩家的两种准确率平均差值推算结算准确率。每种键数最多抽取 30 张原速谱面做回测，每次从训练集中排除该难度的所有成绩。回测包含 BP 样本，不能代表未来每一局的误差。
- 以同一难度最高 PP 去重，模拟新分替换旧分，按降序取前 100 条并用 `0.95^序号` 加权（从 0 开始）。涨幅忽略奖励 PP 和长尾分数。列表按涨幅乘以通过率、破纪录率排序。若预计涨幅都为零，再按单曲 PP 乘以这两项概率排序。官方分项变化单独显示。

### AlphaOSU

推荐来自 [AlphaOSU 在线页面](https://alphaosu.keytoix.vip/self/pp-recommend) 使用的服务。[开源仓库](https://github.com/AlphaOSU/AlphaOSU) 提供模型训练和推理代码。客户端直接读取服务器预测，不在本机训练模型。网页接口可能调整，模型覆盖范围和成绩更新时间由服务端决定。

- 新查询用 `POST /api/v1/login` 提交公开玩家名。以返回的数字 `uid` 作为请求头调用 `GET /api/v1/self/maps/recommend`，使用 mania 模式 3、规则 4、每页 20 条。客户端禁用 Cookie 和自动跳转。进入页面不会自动查询。
- 仅点「同步 osu! 数据」时，额外调用 `POST /api/v1/self/users/synchronize?gameMode=3`，成功后重新读取推荐。限流时不自动重试。[个人更新代码](https://github.com/AlphaOSU/AlphaOSU/blob/main/data_fetcher.py#L648-L728) 使用玩家 BP，线上实际处理进度和每局收录情况无法通过推荐接口直接确认。
- 查询支持 4K、7K、两种键数合并、曲名或难度、星数、通过率、破纪录率和隐藏玩过的谱面。按服务返回顺序显示。部分无匹配关键词会导致服务返回未筛选的列表，客户端会再次核对名称。来源总数包含本页过滤前的记录。
- 预测 PP、当前 PP、两种准确率和概率均取自接口。期望涨幅使用服务给出的 `ppIncrementExpect`，含义为破纪录时的总 PP 增量乘以破纪录率和通过率。星数对应推荐模组。准确率按 PP 计算口径显示，可能与游戏结算画面不同。
- 从 osu! 难度链接、封面路径解析难度 ID 和谱面组 ID，并与推荐编号中的难度、模组、键数和模式交叉核对。无法识别的记录不会进入下载队列。同一难度的不同模组分行显示，收藏和下载按难度 ID 去重，下载任务继续按谱面组合并。

## 软件设置界面

设置功能参考 OPP 的[外观选项](https://github.com/osuplusplus/OPP/blob/eef646046fbadef67ea36d9846134b989d7add0c/src/features/settings/panels/AppearancePanel.tsx)和[侧栏管理](https://github.com/osuplusplus/OPP/blob/eef646046fbadef67ea36d9846134b989d7add0c/src/features/settings/panels/SidebarFeaturesPanel.tsx)。本项目使用 WPF 和 Windows 系统图标实现，保留 Mania Downloader 的原配色和手动保存方式，另支持十六进制自定义主题色。所有外观偏好均保存在本机。

侧栏伸缩参考 BeiYu-北煜的[侧边栏交互演示](https://www.bilibili.com/video/BV1iy2rzjEzG/?t=22)中第 05 种「按钮换位」。图标位置保持不变，开关跟随侧栏右边缘移动。

## osu! 账号和官网搜索

登录参考 [OPP 的本机回调设计](https://github.com/osuplusplus/OPP/blob/eef646046fbadef67ea36d9846134b989d7add0c/src-tauri/src/features/account/oauth.rs) 和 [官方授权码流程](https://osu.ppy.sh/docs/index.html#authorization-code-grant)。使用用户自行注册的应用，默认仅请求 `public identify`。登录期间临时监听 `127.0.0.1:42831`，校验回调路径、Host 和随机 state。取消、超时或收到有效回调后关闭监听。凭据和刷新令牌存入当前 Windows 用户的 DPAPI 加密记录。访问令牌临近过期时自动刷新，遇到 401 最多刷新后重试一次。撤销使用 `DELETE /api/v2/oauth/tokens/current`。官方认证客户端不跟随重定向，账号令牌不会传给镜像、头像服务或 Tracker。

- [osu! API v2](https://osu.ppy.sh/docs/index.html) 的 `me/mania` 和 `users/{user}/mania` 提供资料，头像从 a.ppy.sh 读取。BP 和近期记录来自 `users/{id}/scores/best` 和 `recent`，各读最多 100 条，近期记录含未通过成绩。查询其他玩家时建议也会切换到该玩家。谱面详情的「我的成绩」和列表的无成绩筛选始终查询登录账号。
- [官方私信接口](https://osu.ppy.sh/docs/index.html#using-chat)需要单独授权。普通账号须使用本人注册的应用，额外申请 `friends.read`、`chat.read`、`chat.write` 和 `chat.write_manage`。通过 `friends` 读取好友，用 `chat/channels` 打开对应的 PM。通过 `chat/new` 发送首条私信，已有频道通过 `chat/channels/{id}/messages` 收发。使用 [WebSocket](https://osu.ppy.sh/docs/index.html#websocket) 连接 `wss://notify.ppy.sh` 接收通知，只从核实过的好友私聊读取正文。
- 单谱成绩读取 `beatmaps/{id}/scores/users/{user}`。无成绩筛选查询同一资源的 `/all`，仅把返回空 scores 数组的难度列入结果。404 单独计为未知，网络错误、限流和格式错误会中止本批，可重试。不能由此判定玩家从未玩过。
- 「谱面搜索」用 `beatmapsets/search` 查询关键词，使用 mania 模式和 `cursor_string` 分页。纯数字 SID 和谱面组链接走 `beatmapsets/{id}`，链接带难度 ID 时只保留该组内对应的难度。单独的难度链接走 `beatmaps/{id}`。精准查询未命中时不会改用关键词搜索。结果只展示 mania 难度，按官网顺序排列，按难度 ID 去重。
- 在「谱面筛选」选择 osu! 官网时，[官网搜索参数实现](https://github.com/ppy/osu-web/blob/master/app/Libraries/Search/BeatmapsetSearchRequestParams.php) 中的键数、星数、BPM、时长和 OD 会参与预筛。之后按难度再次执行本地筛选。获取谱包仍走原有选源窗口。
- 「低于 95%」在两组记录中取通过且准确率严格小于 95% 的成绩，按难度去重，保留最低一次。「练习建议」按键数取 BP 的原始星数中位数，推荐下浮 0.4 星到上浮 0.2 星的区间，没有 BP 时参考近期通过成绩。没有把倍速、模组和个人偏好折算进星数。
- 对每张难度优先取最近一次通过记录，其次参考 BP。按本机已有的主键型或首个社区标签分组，至少 3 张且平均准确率低于 95% 才提示，最多 3 组。推荐结果排除 BP 和近期出现过的难度，优先匹配薄弱键型，再按接近中位数排序，按谱面组去重，最多 12 张。官网推荐每批另行排除本机已有。该算法属于软件内的练习建议，样本较少时仅供参考。

## 公开搜索

「谱面筛选」的默认来源「公开目录」使用 [osu.direct 文档](https://osu.direct/api/docs) 描述的 [公开搜索接口定义](https://osu.direct/api/docs/json)。仅请求 GET /api/v2/search。每次请求最多读取 100 个谱面组，按 offset 翻页。先传 mania、键数、关键词、状态和可用的数值条件，再逐难度复核，过滤不同模式或同组不匹配的难度。服务端有索引、分页和全文检索限制，整批搜索以服务实际返回的数据为准。

| 显示项 | 取值方式 |
|---|---|
| 谱面 ID、谱面组 ID、标题、曲师、谱师、难度 | 难度 id、组 id、title、artist、creator、version。creator 是组上传谱师，客串难度作者未必相同 |
| 键数、星数、BPM、时长、OD | mania 难度的 cs、difficulty_rating、bpm、total_length、accuracy |
| LN 占比 | mania 的 count_sliders 除以 count_circles、count_sliders、count_spinners 之和。分母为 0 或缺值时留空。有本地分析时优先使用实际长条数 |
| 游玩、收藏、Rating | 难度 playcount、组 favourite_count、组 rating。公开端点可能返回 0 占位，Rating 非正时按未知处理 |
| 发布时间、上架时间 | submitted_date 与 ranked_date 分开。日期截到日，不把上架时间冒充首次发布时间 |
| 键型和段位 | 公开目录没有统一的完整分类。能按 Beatmap ID 关联时加入本地分析或社区标签，无段位则留空 |

「谱面搜索」首页的封面墙只读取本机 lazer 谱库中的背景。结果列表和试听区按谱面组 ID 从 `https://assets.ppy.sh/beatmaps/{id}/covers/cover.jpg` 读取并缓存封面。加载中或缺图时显示黑胶唱片。在「软件设置 → 常规」关闭「加载谱面封面」会同时停用首页封面墙和结果列表的封面请求。

点击在线试听时，程序按 [osu! 官网的试听地址规则](https://github.com/ppy/osu-web/blob/master/app/Models/Beatmapset.php#L483-L486) 请求 `https://b.ppy.sh/preview/{id}.mp3`，其中 `id` 是谱面组 ID。请求不附带账号令牌、Cookie 或 Tracker 密钥，不跟随重定向，单次最多读取 4 MiB。程序按文件内容识别格式，将 Ogg Vorbis 或 Ogg Opus 解码为最多 15 秒的临时 WAV，MP3 保留原格式。系统播放器关闭后清理临时文件。试听不会加入下载队列。本地条目只读取本机音频。

## Mania Tracker

参考 [4K 搜索页面](https://mania-tracker.com/maps?sKeys=4k)、[7K 搜索页面](https://mania-tracker.com/maps?country=US&sKeys=7k) 和 [公开 API 文档](https://mania-tracker.com/developers)。在「谱面筛选」选择 Mania Tracker 后，软件访问 api.mania-tracker.com 的 GET /api/public/v1/beatmaps/search，使用用户自己的 Bearer 密钥。每批最多读取 48 组，界面每页最多显示 24 组。每次查询最多可浏览 5,000 组。切换到此来源前请先在网站用 osu! 登录并创建密钥。密钥只进入发往该主机的请求头，禁用自动重定向。程序不读取浏览器登录凭据。

- 「软件设置 → 账号 → 启动时预加载首批谱面」默认关闭。启用且默认来源为 Tracker、已配置密钥、筛选入口可见时，启动过程中按上次使用的 4K 或 7K 读取第 1 批 48 组候选，只发送键数与分页参数。后台不自动重试。首次进入筛选页会复用进行中的请求或一分钟内的有效结果，换密钥、条件变化、过期或请求失败时走正常查询流程。
- 「软件设置 → 账号 → 提前查询谱面」默认开启。已配置个人密钥并在「谱面筛选」选择 Mania Tracker 时，编辑关键词、星数或 BPM 后停顿约 600 毫秒，程序可将尚未提交的关键词和适用条件发给 Tracker，只预取第一批列表。提前查询与正式请求共用额度。需要逐张补查 4K 详情、额度不足或服务退避时跳过预取。
- 提前查询只保留一个请求。继续输入会取消旧请求。点击「搜索」或按回车后，程序按密钥和服务器查询参数复用进行中的请求或有效的首批数据，再按提交的条件和当前谱库重新筛选。预取失败或过期时按正常流程搜索，按住 Shift 点击「搜索」会跳过预取和列表缓存。
- 等待首批响应时，「匹配预览」可从有效缓存中重新筛选，也可在传输较慢时读取本次响应中已接收完整的谱面组。每组只预览一张匹配难度，最多 24 组。预览不参与勾选、批量操作或页数统计。只有整批通过校验后才会更新正式结果和列表缓存。
- beatmapId、beatmapsetId、keyCount、stars、bpm、length、od、lnShare、status、playCount、dan.value、dan.label 等按接口映射。lnShare 转为百分数。段位范围使用数值阶梯，在单一 4K、6K 或 7K 时同时发送服务端段位条件，按返回的主段位再次检查。未单独提供 LN 副段位筛选。
- 优先使用 primaryPattern。7K 缺省时取 patterns 第一项。4K 搜索列表经常缺少主键型，程序会保留原始 patterns、skillsets 和 vibro，不用第一项或最高评分猜测。tech 对应 Technical，lnrelease 对应 Release，lnHybrid 对应 Hybrid。4K 支持单独识别 Quadstream、Dumpstream、Handjack、LN Speed、LN Technical 和 LN Walls 等来源标签。
- 4K 单独包含 Jack、Stream、Jumpstream、Handstream、Stamina、Chordjack、Technical 或 LN 时，除「次要键型」外均使用服务端主键型查询。列表缺少主键型时，显示「按查询匹配」，原始标签不变。此快速查询只覆盖该主键型，需要查次要键型时请在高级筛选中指定。多个标签不会从查询条件反推主键型。
- 查看 4K 详情、筛选强度、次要键型以及涉及主键型的复杂组合时，按需访问 GET /api/public/v1/beatmaps?ids=，每批最多 25 张。只合并难度 ID、组 ID、键数匹配且未标记为未分析的详情。仅将 patternStrengths 中 0 到 1 之间的有效数值换算成百分数。强度与本地窗口覆盖率的含义不同。Tracker 没有标签时，允许使用同一难度的本地估算并标明来源。
- [Tracker API 额度](https://mania-tracker.com/developers)按密钥限制，批量详情按难度数扣减额度。客户端在 61 秒内最多消耗 58 个额度，短期内最多缓存 600 条详情，9 分钟后过期。普通翻页不逐张补查。精细筛选可点「停止」取消。评分、日期和收藏等无数据时保留未知，日期可以关联本机公开元数据缓存。
- total 和 totalCapped 表示服务端的候选规模。按键数、星数、BPM、时长、OD、单个 4K 主键型、4K/6K/7K 数值段位及 Ranked、Qualified、Loved、Graveyard 状态筛选时，直接按服务端页码定位，每批仍逐难度复核。首批有整组未通过复核时，自动改为按需筛选。直接跳页时遇到重复或错位的谱面组会保留当前页，允许重试。
- 关键词、7K 键型、长条占比、排除已有等条件需要本地判断。程序按返回顺序保留至少有一张匹配难度的谱面组，按组 ID 去重，每 24 组显示一页。搜索、相邻翻页或补齐本页时，凑够目标页就停止，每次最多读取 3 批新列表，需要 4K 详情时最多 1 批。缓存命中不占次数。远距离跳页会一直查到目标页或候选耗尽。
- 「统计全部」「全选结果」和「全部导入」会补齐所有缺失批次。查完之前不使用候选规模或部分匹配数计算总页数。结束前会用当前谱库复核所有批次，之后总页数固定。已安装、可获取等状态可以刷新，重新搜索时再更新匹配列表。全部导入会重新核对当前谱库。见[测试记录](TESTS.md)。
- 按服务器查询参数及是否需要 4K 详情区分列表缓存，切换密钥时清空。会话内最多保留最近 3 个查询、合计 60,000 张难度。只保存通过校验的候选批次，重新查询时按当前条件重新筛选，按需补齐缺失批次。普通查询从取得新数据的查询结束时起保留 1 分钟。预取的首批从预取完成时起计时，单纯命中不续期。当前查询使用独立的分页索引，翻页无需重新排列整份列表。

## 个人实力

1.3 使用 [Mania Tracker 公开 API 的玩家接口](https://mania-tracker.com/developers)。请求路径均位于同一主机的 /api/public/v1/players/{user}/ 下，使用既有密钥和限速器。先用数字 ID 或 @用户名查基本信息，随后用返回的稳定 ID 按键数请求其他内容。

玩家资料、历史和成绩请求优先复用 HTTP/2 连接。通过限速器后，首次请求最多等待 12 秒。遇到超时或连接中断时，程序会通过同一限速器用 HTTP/1.1 重试一次。切换玩家或离开页面会取消原查询。

| GET 接口 | 页面内容与限制 |
|---|---|
| skills | keymodes 下的 overall 为当前综合实力，analyzedPlays 为已分析成绩，msd 和 patterns 分别用于分项和键型雷达图。dan.rc 和 dan.ln 独立展示。clearWindow 给出样本进度。computedAt 转为本地时间 |
| skill-history | 指定 keys 和 days=90。按 recordedAt 排序，显示 points 中的 overall 和 ratings。曲线按实际时间间隔绘制，区间变化为末次记录减去首次记录。历史末值与当前评分可能不同，分别保留 |
| skill-plays | 指定键数，按默认综合能力顺序取前 30 条。显示 ssr、准确率、模组、倍率、PP、playedAt 和歌曲信息。存在 excluded 时在悬浮说明中展示 |
| recent | 取 Tracker 最新的 100 条已存记录，在本机按 keyCount 筛选。显示 rank 和 setAt 等字段。没有该键数记录时不补造数据 |

只在用户进入“我的数据”后查询。API 不触发网站重新计算。未评级、隐私限制或账号不可用时显示对应提示。雷达图不把缺失项补成零，少于三个已知维度时直接列出数值。程序不会把游玩记录、账号 ID 或个人截图写进分发包。

## 选择谱包下载源

1.6 参考 OPP 的[来源选项](https://github.com/osuplusplus/OPP/blob/eef646046fbadef67ea36d9846134b989d7add0c/src/features/beatmap-downloads/providers.ts)和[各镜像参数](https://github.com/osuplusplus/OPP/blob/eef646046fbadef67ea36d9846134b989d7add0c/src-tauri/src/features/online_beatmaps/providers.rs#L93-L165)，通过独立的 C# 客户端实现。src/UI/PackDialog.cs 提供选择窗口，src/Core/PackClient.cs 处理谱包来源和校验。确认前不会向镜像发送请求。

| 选项 | 主机 | 不包含视频时的参数 |
|---|---|---|
| 小夜 Sayobot | dl.sayobot.cn | novideo 路径段 |
| osu.direct | osu.direct | noVideo=true |
| Nekoha Mirror | mirror.nekoha.moe | noVideo=1 |
| Catboy | catboy.best | novideo=true |
| Nerinyan | api.nerinyan.moe | noVideo=true |
| Hinai | mirror.hinamizawa.ai | novideo=true |
| osu! 官网（浏览器） | osu.ppy.sh | 由用户在浏览器选择 |

每批确认后保存下载计划，任务恢复时沿用。自动获取队列共用 1～6 个下载名额，默认 3 个。同一谱面组或同一目标路径不会同时写入。自动换源先试首选，再按上表前五行去重，Hinai 仅手动选择。镜像请求只含谱面组 ID、视频选项和常规 HTTP 信息，不发送 Tracker 密钥、WebDAV 密码或浏览器登录信息。各来源请求间隔至少一秒，按 Retry-After 限流。HTTPS 只允许当前镜像域名和其子域内最多四次重定向，端口限 443，小夜另允许 25225。响应头等待 20 秒，无数据等待 15 秒，单次传输最多 3 分钟。二进制响应上限 256 MiB，JSON 字节数组包装响应上限 64 MiB。

仅下载有权获取的谱包。临时文件在目标目录中写入，核对 ZIP 结构、条目 CRC、mania 难度、组 ID 和所选难度后才改名，失败或取消时清理临时文件。镜像不续传。目标文件已经存在时重新验证并复用，校验不通过时保留原件。第三方节点可能限流、需要访问权限或变更接口，不能保证每个来源都收录每张谱面。

## 官网与 SayoBot 谱面文本

1.6 参考了 OPP 的[按难度 ID 获取 .osu](https://github.com/osuplusplus/OPP/blob/eef646046fbadef67ea36d9846134b989d7add0c/src-tauri/src/features/online_beatmaps/providers.rs#L224-L233)、[逐源校验和回退](https://github.com/osuplusplus/OPP/blob/eef646046fbadef67ea36d9846134b989d7add0c/src-tauri/src/features/online_beatmaps/download.rs)与[先写临时文件再改名](https://github.com/osuplusplus/OPP/blob/eef646046fbadef67ea36d9846134b989d7add0c/src-tauri/src/features/online_beatmaps/batch.rs#L209-L315)的设计。OPP 的整包镜像列表与单谱来源是两套不同的接口。本程序独立实现单谱双源下载。完整 .osz 可从用户选择的 OPP 输出目录、浏览器下载目录或已授权的本地和 WebDAV 库接收。

- 官网源仅向 osu.ppy.sh 请求 GET /osu/{难度ID}。不发送 Cookie 或密钥，不跟随重定向。按难度 ID 直取可避免推算文件名时的字符差异。[测试样本](https://osu.ppy.sh/osu/5575749)返回 .osu 文本。接口可用性按实际请求为准。
- ChartSource 支持 OfficialFirst、SayoFirst、OfficialOnly 和 SayoOnly。随包配置默认 OfficialFirst，首次使用仍需手动启用。旧配置无此字段时按 SayoOnly 处理。只在首选请求或校验失败后尝试备用源，取消、读取本地缓存和写盘错误不会触发换源。限流等待按来源隔离，单个来源连接失败或超时后等待 15 秒再试该来源。
- 缓存与网络响应均须通过 mania 格式、谱面组、难度 ID 和已知键数校验。新任务逐难度保留键数，旧任务若没有附加难度的键数则复核可用字段。下载队列以原有 SayoBot 目录保存两个来源的谱面，单张文本不计为已拥有的完整包。
- 接收目录只匹配第一层的 .osz，忽略 OPP 的临时文件和备份。先检查组号、所选难度和已知键数，不接受仅按标题猜测的版本。损坏或缺少目标难度的同组文件不阻止后续文件匹配。接收时检查归档内容与 CRC，保留原件。

用户选定的[小夜资源站](https://osu.sayobot.cn/home)提供按谱面组查询的服务，可参考[站点帮助](https://osu.sayobot.cn/support)。以下兼容方式来自本版本的接口实测，第三方可能变更返回格式或节点。

- 仅在启用后使用。对正数谱面组 ID 请求 api.sayobot.cn 的 v2/beatmapinfo，按 sid、bid_data.bid、mode、CS 筛选。按曲师、标题、谱师和难度名推算 .osu 文件名，只请求对应的文本。站点可能返回 text/html 类型的 JSON，仍须解析并验证内容。未提供稳定的原始文件名时可能匹配失败。
- 不同谱面组可同时获取，同一来源的请求发起间隔至少一秒。只有小夜的 .osu 请求允许最多三次重定向，只接受 sayobot.cn 子域、443 或实测的 25225 端口与完全相同的 .osu 文件名。无 Cookie，不使用个人密钥。每次连接和读取有超时，响应上限 16 MiB，按限流响应等待。下载后按 [.osu 文件格式](https://osu.ppy.sh/wiki/zh/Client/File_formats/osu_%28file_format%29) 校验 mania 模式、难度、组、键数和音符。
- **仅 .osu** 模式不请求歌曲、预览、视频或 .osz 整包。只从指定的本地文件夹读取按谱面组 ID 对应的音频。禁止跨目录、文件链接、同名覆盖。按谱面 AudioFilename 原样入包，逐条校验 CRC 与目标难度 ID。未做音频指纹或时轴匹配。没有对应音频时保留待获取资格，界面显示待音频。缺少单独主音轨或 AudioFilename 是 virtual 时，保留谱面文本并等待完整包。
- 音频只从用户指定的文件夹按编号匹配。支持以谱面组 ID 命名的音频文件、纯数字子目录，以及组 ID 加空格开头的 Songs 子目录。对子目录要求音频原名一致。多个 Songs 目录匹配时不自行选择。FileSystemWatcher 观察文件变化，队列定时检查到变更后按组再匹配。监听事件可能丢失，用户仍可手动重新匹配。
- 缓存谱面可在队列中单独查看键型分析。扫描本地谱库时，保存目录下的 SayoBot 子目录按谱面文本索引，单独的 .osu 不计入已有谱包。
- src/Core/ChartClient.cs 处理两个来源的请求。src/Core/SayoCharts.cs 处理换源、缓存和本地打包。src/UI/Sayo.cs 提供批量下载入口。配置字段 SayoEnabled 默认为 false，SayoMusic 默认为空。

## 官方入口与联网文件库

- [osu! API 文档](https://osu.ppy.sh/docs/index.html) 把谱包下载路由标为 lazer 专用，普通第三方 OAuth 不能使用该路由。[Tracker API 文档](https://mania-tracker.com/developers) 中的谱面查询提供元数据，未列出整包下载路由。应用不读取网页登录凭据。
- [lazer 桌面启动代码](https://github.com/ppy/osu/blob/master/osu.Desktop/Program.cs)、[协议解析](https://github.com/ppy/osu/blob/master/osu.Game/Online/Chat/MessageFormatter.cs) 和 [游戏链接处理](https://github.com/ppy/osu/blob/master/osu.Game/OsuGame.cs) 说明了按难度 ID 或谱面组 ID 打开详情的处理方式。程序用配置的游戏程序打开 osu://b/ 或 osu://s/ 详情页。用户在游戏中决定是否下载。“连续看谱”只在游戏文件中识别到当前组后才继续打开下一组。
- [官网添加谱面说明](https://osu.ppy.sh/wiki/en/Client/Installation) 介绍了网站的下载方式。本软件仅打开谱面页，接收目录中的 .osz 需经过谱面 ID 与归档检查。
- WebDAV 使用 [RFC 4918 的目录读取方式](https://www.rfc-editor.org/rfc/rfc4918#section-9.1)，用 Depth 1 的 PROPFIND 获取所选文件夹第一层清单。只对同源同目录下符合命名规则、与任务匹配的文件发 GET。拒绝重定向、网址中携带的登录凭据和查询参数。除本机回环测试外要求 HTTPS。请求发起间隔至少 800 毫秒，收到响应头后可并行接收不同谱包，遇临时错误限次退避。
- 下载限制 2 GiB。中断时保留 .part 和强 ETag。按 [HTTP If-Range](https://www.rfc-editor.org/rfc/rfc9110#section-13.1.5) 请求续传，校验响应范围与总长度。收到完整响应则从头写入。校验 ZIP 条目 CRC、谱面组及请求的难度 ID 后才移入最终目录，同名文件不会覆盖。

## 本机和文件获取

- [lazer 文件存储说明](https://github.com/ppy/osu/wiki/User-file-storage) 介绍了内容寻址的文件结构。程序在指定仓库的 files 下只读识别 osu file format 文件头，按谱面内容中的 ID、谱面组和 SHA-256 建索引。文件仓库可能残留旧版本和待清理文件，识别结果与游戏内实际列表可能有差异。
- 若存在兼容版本的 online.db，用 SQLite 的只读、immutable 模式读 beatmap_tags、tags、osu_beatmaps、osu_beatmapsets 的公开标签和日期。它不能证明用户拥有某张谱面。缺少或不兼容时跳过补充。仅在本机查询，按 Beatmap ID 关联。缓存更新后可重扫。
- ICatalog 只提供元数据。文件模块支持授权 WebDAV 目录、本机、同步盘、映射盘、浏览器下载目录和共享目录。未匹配时保留待获取项。复制时按组去重，优先依据正数 Beatmapset ID。无组 ID 时按包路径合并，无谱面 ID 时按内容哈希去重。不同版本仍须通过所选难度 ID 校验。
- 使用 [lazer 桌面入口的文件导入机制](https://github.com/ppy/osu/blob/master/osu.Desktop/Program.cs) 向指定的 osu!.exe 传递独立临时副本路径。程序不向游戏仓库写文件。游戏识别谱面后，按设置清理临时副本。
- 清理原包前，软件从 client.realm 的临时只读副本核对所有 .osu 的 SHA-256 是否属于同一个未标记删除的谱面组，再核对 files 中的谱面内容。只删除创建时有记录、路径和修改时间符合记录且内容与发送副本一致的 .osz。检查不包含逐首播放或音频完整性验证。
- 程序拒绝跨目录压缩项、单谱超过 16 MiB、解压合计超过 3 GiB 或多于 20,000 项的包。队列源包上限 2 GiB。压缩包按流校验，不解压到游戏目录。对服务请求有超时和最大响应限制。公开目录发出请求后至少间隔 780 毫秒，Tracker 谱面列表为 500 毫秒，其他 Tracker 请求为 1,150 毫秒，封面间隔至少 350 毫秒、并发最多 3。Tracker 首批返回后，全量读取列表时最多提前请求下一批，按页码顺序校验并写入缓存。需要补查 4K 详情时按顺序读取。所有 Tracker 请求共用滚动额度。收到 429 或 503 后，等待期结束后的一分钟内暂停预取。列表请求超时或连接意外断开会自动重试一次。限流和临时繁忙响应按 Retry-After 退避，长时间等待会提示用户。
 
## 程序结构

- src/Core/Player.cs 负责账号识别与个人数据接口。src/UI/PlayerPage.cs 和 PlayerGraphs.cs 负责个人实力、成绩和交互图表。
- src/Core/Online.cs 包含统一搜索接口、两个适配器和限速客户端。TrackerPages.cs 处理服务器分页和缺失批次，TrackerSearchCache.cs 复用近期搜索数据，src/UI/Pagination.cs 实现跳页操作。
- src/Core/Library.cs 负责扫描、只读关联与 ZIP 检查。Analysis.cs 负责特征与估算规则。
- src/Core/Transfers.cs 负责复制、谱包校验与游戏分发。Session.cs 集中维护选择、查询和队列状态。BulkImport.cs 负责读取全部结果、按谱面组匹配、持久化待获取项与分批发送。
- src/Core/RemoteLibrary.cs 负责联网目录和下载。Acquisition.cs 负责已有队列的匹配、游戏文件通知与浏览器接收。src/UI/Connection.cs 提供详情入口和联网设置。不会把网络元数据里的路径当作文件来源。先加载完所有可获取的页，再逐难度复核同一份筛选条件。只含散装 .osu 的目录不能替代完整的谱包。文件缺失时会记录待获取任务，重新扫描匹配到文件后自动导入。
- src/Core/Model.cs 定义模型、筛选和 SQLite 持久化。WPF 界面位于 src/App.cs 与 src/UI，采用 C# 构建控件和事件驱动的视图状态，未引入第三方 MVVM 框架。
- 试听时使用 [NVorbis 0.10.5](licenses/NVorbis.txt) 解码 Ogg Vorbis，使用 [Concentus.Oggfile 1.0.7](licenses/Concentus.Oggfile.txt) 读取 Ogg Opus 音频并由 [Concentus 2.2.3](licenses/Concentus.txt) 解码。
- 软件本身不附带歌曲、谱面和个人数据库。依赖 .NET 10 WPF、Microsoft.Data.Sqlite、SQLitePCLRaw 和 SQLite。SQLitePCLRaw © 2014–2024 SourceGear, LLC，遵循 [Apache 2.0](licenses/Apache-2.0.txt)。其他通知及许可见 licenses 目录。
