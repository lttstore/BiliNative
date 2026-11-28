# 番剧（PGC）与直播原生播放：评估与排期

本文档界定番剧/影视（PGC）与直播在原生播放器中的接入方案：现状、视频流协议、弹幕与互动消息通道、页面路由，以及分阶段排期。第一阶段（网络与协议层）已经落地，接口见 `src/BiliNative.Network/Apis/PgcApi.cs`、`LiveApi.cs` 与 `src/BiliNative.Network/Live/`。

## 0. 依据与可信度

| 标记 | 含义 |
| --- | --- |
| （实测） | 由 `BiliNative.Network.Smoke pgc-live`、`BiliNative.Media.Smoke pgc-probe / live-probe` 或直接 GET 请求得到的实际返回 |
| （代码） | 读本仓库源码得到的现状 |
| （推断） | 来自公开资料或网页端行为，涉及写操作（上报、追番、发弹幕）而未实测 |

实测请求来自中国大陆以外的 IP（出口地区可用 `/x/web-interface/zone` 查询）。这一点直接影响 PGC 的地区限制结论，见 2.3.5。只读实测同时覆盖匿名与登录两种状态；直播消息通道只做过匿名连接。

---

## 1. 现状

### 1.1 各入口的点击行为（代码）

| 入口 | 数据来源 | 点击后 |
| --- | --- | --- |
| 首页「直播」房间卡 | `LiveApi.GetRoomsAsync` → `HomeCards.Live` | `HomeCardFactory.OpenLink` 用系统浏览器打开 `https://live.bilibili.com/{roomId}` |
| 首页「追番」「影视」各区卡片（我的追番/追剧、推荐、猜你喜欢） | `PgcApi.GetTabAsync` → `HomeCards.Season`（`PgcTabView`） | 同上，打开 `PgcCard.Url`（`/bangumi/play/ss{id}` 或卡片 `link`） |
| 首页「热门 › 排行榜」番剧/国创/纪录片/电影/电视剧分类 | `PopularApi.GetSeasonRankingAsync` → `HomeCards.Season` | 同上，打开网页 |
| 搜索结果「番剧」「影视」tab | `SearchApi.SearchSeasonsAsync` → `SearchPage.ToItem` | `HomeCardFactory.OpenLink` 打开网页 |
| 搜索结果「直播」 | 无：`SearchPage` 只有视频、番剧、影视、用户四个 tab | — |
| 我的 › 收藏「我的追番 / 我的追剧」 | 无：`MineFavoriteTab` 只列自建收藏夹与订阅的收藏夹/合集，追番追剧筛选未实现 | — |
| 我的 › 收藏夹内容 | `LibraryApi` 只保留 `type == 2`（稿件）的条目 | 收藏夹里的番剧条目被过滤掉，不显示 |
| 我的 › 历史 | `LibraryApi` 只保留 `business == archive` 的条目 | 番剧、直播的观看记录被过滤掉，不显示 |
| 首页「追番」页头「我的追番」按钮（规格见 `02-main-window.md` 7.4） | 未实现 | — |

结论：PGC 与直播目前没有任何入口进入原生播放器；能看到的卡片一律跳网页，收藏与历史里的 PGC/直播条目被丢弃。

### 1.2 UGC 播放链路各环节的可复用性（代码）

| 环节 | 现有实现 | PGC | 直播 |
| --- | --- | --- | --- |
| 取流 | `PlaybackController.StartAsync` 固定调用 `PlayerApi.GetPlayUrlAsync(Bvid, Cid)` | 需改为按内容类型取流。`PgcApi.GetPlayUrlAsync` 返回的 `PgcPlayUrl.Stream` 就是 `PlayUrlInfo`（同一 `PlayerApi.Map` 映射），其后的 `LoadAsync`/`PickVideo`/`PickAudio`/`BuildSource` 可原样使用 | 不复用。直播是单路无时长的 FLV/HLS 地址，`BuildSource` 的 EDL 多轨与 `DurationSeconds` 前提不成立 |
| 当前条目标识 | `PlaybackController._current = (Bvid, Cid)`，`ReloadStreams`/`OnPlaybackError`/`ReloadExpiredPlayUrl` 都按它重取 | 要换成能表达 `ep_id` 的键（同一 `cid` 在 PGC 中对应唯一 `ep_id`，但重取必须走 PGC 接口） | 键为 `room_id` |
| 画质与编码 | `ApplyQualities`、`PickVideo`、`CodecOrder`、`QualityLadder`/`AutoQualityMonitor` | 可复用：`accept_quality`/`support_formats`/DASH 结构与 UGC 相同 | 不复用：直播 `qn` 体系（80…30000）不同，换画质需要重新请求 `getRoomPlayInfo` 并重开流 |
| 无缝切换画质 | `MpvPlayer.SelectVariant` + `QualityBridge` | 可复用 | 不适用 |
| CDN 节点选择 | `CdnOptimizer.PrepareAsync(DashStream, DashStream?, PlayUrlInfo)`、`CdnUrl.ResolveForHost` | 可复用：PGC 流同为 `upos-*.bilivideo.com` / `*.akamaized.net`，`StreamHostExtractor` 的排除规则照常生效（akamaized 不是改写目标，只作原样候选） | 不复用：线路由 `url_info[]` 的 host 列表给出，按列表顺序切换即可 |
| 地址过期 | `PlayUrlInfo.ExpiresAt`（URL 的 `deadline`）+ `ReloadExpiredPlayUrl` | 可复用：PGC 地址同样带 `deadline`（实测约 2 小时） | 改用 `LivePlayInfo.ExpiresAt`（URL 的 `expires`，实测约 1 小时）；直播流一旦连上，过期不影响已建立的连接，只影响断流重连 |
| 试看 | `PlayUrlRequest.TryLook`（UGC 游客 720P/1080P 试看） | 不适用。PGC 的「试看」是整集换成 3/6 分钟 MP4 片段，见 2.3.3 | 不适用 |
| 弹幕 | `DanmakuController` 按 `(Cid, Aid)` 拉 `seg.so` 分段，`DanmakuApi.PostAsync` 发送 | 可复用：PGC 分集弹幕同样以 `cid` 为 `oid`、`aid` 为 `pid` | 不复用：改为 WebSocket 推送，见 3.4 |
| 进度上报 | `WatchProgressReporter` → `InteractionApi.ReportProgressAsync`（`/x/v2/history/report`，只带 aid/cid/progress） | 需改。PGC 进度要带 `epid`/`sid`/`type=4`/`sub_type` 走心跳，否则历史与「看到第 N 话」不对应，见 2.5 | 不上报进度 |
| 分 P / 下一集 | `VideoDetail.Parts`（`VideoPart(Cid, Page, Title, Duration)`），`PlaybackController.OnEndReached` 取下一个 Part | 结构上可承载（集 = Part），但「下一集」要跳过预告/花絮分区、遇到会员集要按权限处理 | 不适用 |
| 详情与右侧面板 | `IPlayerDetailSource.GetDetailAsync(PlayerLaunchRequest)` 返回 UGC 形状的 `VideoDetail`（UP 主、三连统计、分 P）；`GetRelatedAsync(bvid)` | 需新数据源与面板形态，见 4.3 | 需新数据源与面板形态，见 4.3 |
| 评论 | `IPlayerDetailSource.GetCommentsAsync(aid, …)`（评论区 `type=1`） | 可复用：分集评论区就是该集 `aid` 的 `type=1` 评论区；`PgcSeasonRights.AllowComments` 为 false 时关闭 | 无评论区 |
| 点赞/投币/收藏 | `InteractionApi` 以 `aid` 为参数 | 点赞、投币可按分集 `aid` 复用；「收藏」在 PGC 中变为「追番/追剧」，接口不同 | 不适用（直播是关注主播） |
| 离线缓存 | `DownloadManager.Runner` 固定调用 `PlayerApi.GetPlayUrlAsync`；任务以 `Bvid`/`Cid` 为键 | 需加 PGC 取流分支；受 `allow_download`/`only_vip_download` 约束，见 2.7 | 不适用 |
| 视频卡片悬停预览 | `VideoCardPreview` 调 `PlayerApi.GetPlayUrlAsync` | 番剧卡可不做预览 | 官方直播卡悬停会播实时预览（`02-main-window.md` 6.3），可作为后续项 |

---

## 2. 番剧 / 影视（PGC）

### 2.1 数据模型与标识

- **season**（剧集/季）：`season_id`（ss 号），所属 `media_id`（md 号，影视条目），`type`：1 番剧、2 电影、3 纪录片、4 国创、5 电视剧、7 综艺（实测见 `PgcSeasonType`）。同一系列的各季（第二季、剧场版）在 `seasons[]` 中互相列出。
- **episode**（分集）：`ep_id`（ep 号）。每集背后是一个普通稿件：`aid`/`bvid`/`cid` 都存在且唯一，弹幕、评论、点赞投币都挂在这个 `aid`/`cid` 上（实测：ep733316 → av478818261 / cid 1022370693）。
- 对应关系：`ep_id` → 唯一的 (`aid`, `cid`)，`ep_id` → 唯一 `season_id`。反向从 `aid` 找 `ep_id` 需要查 season。
- 分集按 `episodes[]`（正片）与 `section[]`（预告、花絮、PV、OP/ED、番外篇等，`type` 1 预告类 / 2 其他）分开列出；`section_type` 标注分集所在分区。
- 分集 `status`：2 可免费观看（含「限免」「预告」角标），13 大会员专享；其他值（付费、用券、单点）一律视为付费（`PgcEpisodeAccess`）。角标文字与底色在 `badge_info`。
- `skip.op` / `skip.ed`：片头片尾区间（秒），没有时为 0-0；取流响应的 `clip_info_list` 给同样信息并附提示语「即将跳过片头」（实测天官赐福 ep350302：OP 120-229，ED 1383-1474）。

### 2.2 详情接口（实测）

| 接口 | 用途 | 说明 |
| --- | --- | --- |
| `GET /pgc/view/web/season?season_id=` 或 `?ep_id=` | 剧集详情 | 信封 `{code, message, result}`，无需 WBI。含标题、封面、评分、`styles`/`areas`、`new_ep.desc`（更新说明）、`stat`（`favorites` 为追番数，`follow_text` 为现成文案）、`rights`、`payment.tip`、`up_info`、`user_status`、`episodes`、`section`、`seasons`。不存在时 `-404` |
| `GET /pgc/view/web/season/user/status?season_id=` | 观看者状态 | `follow`/`follow_status`（1 想看、2 在看、3 看过）、`pay`、`area_limit`、`progress{last_ep_id, last_ep_index, last_time(秒)}`（仅登录） |
| `GET /pgc/view/web/ep/list?season_id=` | 只要分集列表 | 字段与 season 详情中的 `episodes`/`section` 相同 |

注意：同一 season 在匿名与登录状态下 `episodes[]` 的条数可能不同（实测凡人修仙传：匿名 317 条，其中 117 条为「预告」角标；登录后 201 条，预告移入 section）。界面应以 `section_type` 与分区为准，不以条数作判断。

### 2.3 取流

#### 2.3.1 接口与参数（实测）

`GET /pgc/player/web/v2/playurl`，参数：`ep_id`（必需）、`cid`（可选）、`qn`、`fnval`（4048 = 全部 DASH 能力，与 UGC 相同的位定义）、`fnver=0`、`fourk=1`、`from_client=BROWSER`、`drm_tech_type=2`。无需 WBI 与 dm_img。

响应 `result`：

- `video_info`：与 UGC `/x/player/wbi/playurl` 的 `data` 同构（`quality`、`format`、`timelength`、`accept_quality`、`accept_description`、`support_formats`、`dash{video[],audio[],dolby,flac}`、`durl[]`），另有 `is_preview`、`status`、`is_drm`、`clip_info_list`、`durls`。第一阶段由 `PlayerApi.Map` 直接映射为 `PlayUrlInfo`。
- `play_check.play_detail`：`PLAY_WHOLE` 整集、`PLAY_PREVIEW` 试看、`PLAY_NONE` 不可播；不可播时附 `limit_play_reason`（实测 `AREA_LIMIT`）。
- `play_view_business_info`：分集 `aid`/`bvid`/`cid`/`ep_status`，`season_id`/`season_type`，观看者 `is_login`、`vip_info.real_vip`、`watch_progress`、`follow_info`。
- `view_info`：大会员引导素材（`pay_tip` 图片与链接），原生界面不使用。

旧接口 `/pgc/player/web/playurl` 仍可用，`result` 直接是 `video_info` 的内容；不可播时以 `code -10403`「抱歉您所在地区不可观看！」返回。第一阶段统一使用 v2，并把 `PLAY_NONE` 也转换为 `BiliErrorCodes.PgcPlaybackDenied`（-10403）抛出，消息为 `limit_play_reason`。

#### 2.3.2 画质、编码、杜比与 HDR（实测）

- 匿名：免费集只下发 480P 及以下（`support_formats` 中 64 及以上标 `need_login`，112/120/125 另标 `need_vip`）；`quality` 默认 32。
- 大会员账号登录：同一集下发 125 HDR（HEVC）、120 4K（AVC/HEVC/AV1）、112、80、64、32、16 共 19 路视频，3 路音频；会员集同样整集下发。
- 杜比全景声、Hi-Res 结构与 UGC 相同（`dash.dolby`、`dash.flac`）；实测样本均为空。杜比视界（126）、HDR Vivid（129）的 `qn` 与 UGC 共用 `VideoQuality`。
- `is_drm` 实测均为 false。出现 true 的内容（部分院线电影）原生播放器无法解密，应按不可播处理并引导网页（需产品确认，见第 6 节）。

#### 2.3.3 试看片段（实测）

无权观看整集时（未登录或非大会员看会员集）：`is_preview = 1`、`play_detail = PLAY_PREVIEW`，**没有 DASH**，只有一段 `durl` MP4（实测 180 s 或 360 s，480P），而 `timelength` 仍是整集长度。`PgcPlayUrl.PlayableMilliseconds` 给出片段的实际长度。播放器需要：

- 进度条按片段长度显示，或按整集显示并在片段末尾处画出「试看结束」边界；
- 片段播完后显示大会员引导，而不是自动下一集；
- 画质菜单只显示片段的画质。

#### 2.3.4 请求头（实测）

PGC 的 DASH 地址与 UGC 一样要求 `Referer: https://www.bilibili.com/` **和** 浏览器 `User-Agent`：两者齐全返回 206，缺任一项返回 403。`MpvPlayer.SetHttpHeaders` 现有设置即可满足。

#### 2.3.5 地区与权限限制（实测）

- 请求来自大陆以外的 IP 时，大部分日本番剧、欧美剧（实测：名侦探柯南、孤独摇滚！、老友记、风骚律师等）返回 `PLAY_NONE` / `AREA_LIMIT`，登录与否、是否大会员都一样；season 详情照常返回，`rights.area_limit` 非 0，但 `user_status.area_limit` 仍为 0，**不能用详情字段预判**，只能以取流结果为准。
- 国创、纪录片、综艺中有大量在海外可播的条目（实测凡人修仙传、天官赐福、深空彼岸、人生一串等）。
- 界面表现：`PgcPlaybackDenied` → 画面中央提示「当前地区不可观看」，保留详情与评论；`PLAY_PREVIEW` → 试看提示条 + 片尾引导；未登录且只能看 480P → 画质菜单 64 以上项提示登录。

### 2.4 弹幕

- 拉取：与 UGC 完全相同，`/x/v2/dm/wbi/web/seg.so?type=1&oid={cid}&pid={aid}&segment_index=`（`DanmakuController` 可直接复用）。season 详情的 `stat.danmakus` 是整季总数。
- 发送：同 `/x/v2/dm/post`，`oid=cid`、`aid=分集 aid`（推断：网页端番剧发弹幕请求与 UGC 同一接口）。
- 差异：分集 `rights.allow_dm` 为 0（`PgcEpisode.AllowDanmaku = false`）时不允许发送（实测柯南分集为 0），弹幕输入框应置灰；试看片段只覆盖前几分钟，弹幕只需加载对应分段。

### 2.5 进度上报与追番状态

- 网页端番剧进度走播放心跳 `POST /x/click-interface/web/heartbeat`（推断，写操作未实测）：`aid`、`cid`、`epid`、`sid`（season_id）、`type=4`（PGC）、`sub_type`（season 类型）、`played_time`（秒）、`real_played_time`、`realtime`、`start_ts`、`dt=2`、`play_type`（1 开始、0 播放中、4 结束一类取值）、`csrf`。UGC 的 `/x/v2/history/report` 只带 aid/cid，历史中不会形成「看到第 N 话」。
- 读取：`PgcApi.GetUserStatusAsync` 的 `LastEpisodeId`/`LastPositionSeconds`；取流响应 `watch_progress` 给同一信息（实测账号在该季无进度，两处均为 0，`watch_progress.last_time` 的单位在接入时用非零样本确认）。
- 追番/取消追番：`POST /pgc/web/follow/add`、`/pgc/web/follow/del`（`season_id` + `csrf`，推断）。状态读取用 `follow`/`follow_status`。
- 我的追番/追剧列表：`GET /x/space/bangumi/follow/list?vmid=&type=1|2&follow_status=&pn=&ps=`（推断），用于「我的 › 收藏」的追番/追剧筛选与首页「我的追番」按钮。

### 2.6 选集与分区

- 正片 `episodes[]` 按顺序构成选集列表；`section[]` 每个分区单独成组（预告、花絮、PV、番外…），官方客户端在右侧面板以分区 tab 切换。
- 同系列其他季来自 `seasons[]`，切季需要重新请求 season 详情。
- 自动下一集只在正片内前进；下一集为会员集且观看者无权限时，停在片尾引导，不自动进入试看。
- 「跳过头尾」是番剧专有开关（`03-player-window.md` 设置面板），数据来自 `skip`/`clip_info_list`。

### 2.7 离线缓存

- 规则：`rights.allow_download = 0` 时「缓存」按钮显示「版权受限」并禁用；`only_vip_download = 1` 且非会员时走大会员引导（`03-player-window.md` 缓存按钮规格）。
- 技术上可复用：DASH 流与 UGC 一致，`DownloadManager` 只需按 `ep_id` 取流；任务键可沿用 `Bvid`/`Cid`（分集稿件唯一），另存 `ep_id`/`season_id` 用于在「我的缓存」中按季归组。
- 试看片段与 DRM 内容不提供缓存。

---

## 3. 直播

### 3.1 房间信息与开播状态（实测）

| 接口 | 用途 | 说明 |
| --- | --- | --- |
| `GET /room/v1/Room/room_init?id=` | 短号解析与状态 | 返回长号 `room_id`、`short_id`、`uid`、`live_status`（0 未开播、1 直播中、2 轮播）、`is_hidden`/`is_locked`/`encrypted`。其他接口一律用长号 |
| `GET /room/v1/Room/get_info?room_id=` | 标题、分区、封面、关键帧、人气、粉丝数、标签 | `live_time` 为北京时间字符串 |
| `GET /xlive/web-room/v1/index/getInfoByRoom` | 网页端用的聚合信息 | 未签名返回 -352，第一阶段未使用 |

开播状态变化在消息通道中以 `LIVE`/`PREPARING` 推送（3.4.5），不必轮询。

### 3.2 取流（实测）

`GET /xlive/web-room/v2/index/getRoomPlayInfo?room_id=&protocol=0,1&format=0,1,2&codec=0,1,2&qn=&platform=web&ptype=8&dolby=5&panorama=1`，无需 WBI。

- 结构：`playurl_info.playurl.stream[]`（`protocol_name`：`http_stream` = FLV 长连接，`http_hls` = HLS）→ `format[]`（`flv` / `ts` / `fmp4`）→ `codec[]`（`avc` / `hevc` / `av1`，每项有 `current_qn`、`accept_qn[]`、`base_url`、`url_info[]`）。
- 地址拼接：`url_info[i].host + base_url + url_info[i].extra`，每个 `url_info` 就是一条线路（实测每路 2 条，如 `d1--ov-gotcha07` 与 `…07b`）。`LiveStream.Lines` 已拼好。
- 画质：`g_qn_desc` 列出房间全部画质（30000 杜比、20000 4K、15000 2K、10000 原画、400 蓝光、250 超清、150 高清、80 流畅），`accept_qn` 是当前协议/封装/编码能请求的画质。换画质要带新 `qn` 重新请求。
- 匿名限制：匿名请求 `qn=10000` 时，有的房间直接给 10000，有的房间只给 250（`accept_qn` 仍列出 10000、400、250），实测两个房间结果不同；登录后的上限未实测。同一房间可同时提供 AVC、HEVC 与 AV1（AV1 实测只在 HLS fMP4 下出现）。
- 过期：`extra` 中 `expires` 约为请求后 1 小时；`LivePlayInfo.ExpiresAt` 取最早值。已建立的 FLV 连接不受影响，断流重连前需检查是否过期并重新请求。
- 请求头：实测海外线路（`ov-gotcha`）不校验 Referer 与 UA（四种组合都是 200）。仍建议沿用 `Referer: https://live.bilibili.com/` 与浏览器 UA，国内线路的校验情况在接入时复测。

### 3.3 libmpv 播放参数（实测）

三种封装均能由 libmpv 解出画面与声音（`live-probe`，1280×720 H.264 + AAC 48 kHz）：

| 封装 | 首帧 | 播放中缓冲（demuxer-cache-duration） | 结论 |
| --- | --- | --- | --- |
| HTTP-FLV / AVC | 0.9–1.1 s | 稳定约 4.7–5.4 s | 首选：起播最快、最稳 |
| HLS TS / AVC | 2.9 s | 在 0.4–3.7 s 之间按分片锯齿波动 | 备选：FLV 不可用时使用 |
| HLS fMP4 / AVC | 2.6 s | 在 0–1.9 s 波动，实测出现一次缓冲 | 不作首选 |

建议选项（直播专用，替换 `MpvPlayer` 默认的点播网络选项）：

```
cache=yes
demuxer-max-bytes=32MiB
demuxer-max-back-bytes=0            # 直播不回看，不留后向缓冲
demuxer-readahead-secs=5
cache-pause-initial=no              # 拿到数据立即起播
cache-pause-wait=1
demuxer-lavf-analyzeduration=0.5    # 缩短探测
demuxer-lavf-o=fflags=+nobuffer
network-timeout=10
stream-lavf-o=reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=4
```

- 延迟：FLV 起播时 CDN 一次推送约 5 s 的 GOP 缓存，这部分直接成为播放延迟（两种选项下都约 5 s）。降低延迟的做法是起播后以 1.05–1.1 倍速追帧，直到缓冲降到约 1.5 s 再恢复 1 倍速；不建议用 `profile=low-latency`，它关闭缓存暂停，弱网下更容易卡顿。
- 断流：`stream-lavf-o` 的 reconnect 只覆盖短暂中断。FLV 长连接被服务器关闭时 mpv 报 end-file（EOF），此时：主播已下播（消息通道收到 `PREPARING`）→ 显示「主播已下播」；否则先换 `Lines` 中下一条线路，线路用尽或 `ExpiresAt` 已过 → 重新请求 `getRoomPlayInfo`，退避 1/2/4…30 s。
- `keep-open` 对直播无意义；进度条、倍速、seek 对直播隐藏（轮播状态同样按直播处理）。

### 3.4 弹幕与互动消息通道

#### 3.4.1 服务器与令牌（实测）

`GET /xlive/web-room/v1/index/getDanmuInfo?id={room_id}&type=0&web_location=444.8`，**必须 WBI 签名**（未签名返回 -352）。返回 `token`（约 256–260 字符）与 `host_list[]`（`host`、`port`、`wss_port`、`ws_port`），实测为 `hw-sg-live-comet-0x.chat.bilibili.com`、`bd-sz-live-comet-mixed-01.chat.bilibili.com`、`broadcastlv-mixed.chat.bilibili.com`，`wss_port` 443。连接地址 `wss://{host}:{wss_port}/sub`。令牌每次重连前重新获取。

#### 3.4.2 封包格式（实测，`LivePacketCodec`）

每个包 16 字节大端头 + 包体：

| 偏移 | 长度 | 字段 |
| --- | --- | --- |
| 0 | 4 | 包总长（含头） |
| 4 | 2 | 头长，固定 16 |
| 6 | 2 | 协议版本：0 JSON 明文、1 心跳/认证明文、2 zlib 压缩包体、3 brotli 压缩包体 |
| 8 | 4 | 操作码：2 心跳、3 心跳回复、5 通知消息、7 认证、8 认证回复 |
| 12 | 4 | 序号，客户端发 1 |

- 版本 2/3 的包体解压后是若干个完整的版本 0 包，需继续逐个拆包；一个 WebSocket 消息里也可能连续放多个包。
- 心跳回复（操作码 3）包体为 4 字节大端整数，旧版是人气值；实测现在恒为 1，人气要看消息通道的 `ONLINE_RANK_COUNT`/`WATCHED_CHANGE`。

#### 3.4.3 认证与心跳（实测）

- 连接后立即发认证包（操作码 7，版本 1）：`{"uid":0,"roomid":长号,"protover":3,"buvid":"<buvid3>","platform":"web","type":2,"key":"<token>"}`；回复操作码 8，包体 `{"code":0}` 为成功。
- 认证成功后立即发第一个心跳，之后每 30 s 一次（操作码 2，版本 1，包体 `[object Object]`）。约 70 s 收不到任何数据视为断线。
- `LiveMessageClient`：取令牌 → 连接 → 认证 → 心跳 → 收包分发；任何失败（取令牌失败、连接失败、认证被拒、超时、服务器关闭）都换一个服务器、重取令牌，按 1/2/4…30 s 退避重连，认证成功后退避复位。

#### 3.4.4 匿名连接的限制（实测）

匿名（uid 0，带匿名 buvid3）可以连接并认证成功，没有被拒。但服务器会先推送 `LOG_IN_NOTICE`：「为保护用户隐私，未登录无法查看他人昵称」，之后：

- `DANMU_MSG`：照常推送，但用户名打码（如 `王**`），uid 为 0；
- `INTERACT_WORD_V2`、`SEND_GIFT_V2`：用户名打码，uid 缺省；
- `SUPER_CHAT_MESSAGE`、`ENTRY_EFFECT`：用户名、uid 不打码；
- 推送量正常，没有观察到限流（实测一个约 14 万人气的房间 60 s 收到 208 条，其中 19 条弹幕、93 条进场、2 条礼物）。

登录后应以账号 uid（`DedeUserID`）认证以获得完整昵称；`LiveMessageClientOptions.Uid` 为空时客户端自动这样做。

#### 3.4.5 常见 cmd（实测字段，`LiveMessageParser`）

`cmd` 可能带后缀（`DANMU_MSG:4:0:2:2:2:0`），按 `:` 之前的部分识别。

| cmd | 含义 | 关键字段 | 强类型 |
| --- | --- | --- | --- |
| `DANMU_MSG` | 弹幕 | `info[0]`：[1] 模式（1 滚动 4 底部 5 顶部）、[2] 字号、[3] 颜色、[4] 发送时间（ms）、[13] 表情弹幕对象（含 `url`，普通弹幕为字符串 `"{}"`）；`info[1]` 文本；`info[2]` [uid, 用户名, …]；`info[3]` 粉丝牌 [等级, 名称, 主播名, 房间号, …]；`info[7]` 大航海等级 | `LiveDanmakuMessage` |
| `SEND_GIFT` | 礼物（JSON） | `uid`、`uname`、`giftId`、`giftName`、`num`、`action`、`coin_type`（gold/silver）、`total_coin` | `LiveGiftMessage` |
| `SEND_GIFT_V2` | 礼物（新版，实测已取代 `SEND_GIFT`） | `data.pb`：base64 protobuf；1 uid、2 用户名、3 头像、8 粉丝牌、10 礼物 {1 id、2 名称、3 数量、7 总价（按样本推断）、8 币种、18 动作} | `LiveGiftMessage` |
| `INTERACT_WORD` / `INTERACT_WORD_V2` | 进场、关注、分享 | V1 为 JSON（`uid`、`uname`、`msg_type`、`timestamp`）；V2 为 `data.pb` protobuf（1 uid、2 用户名、5 msg_type、7 时间戳）；`msg_type` 1 进场、2 关注、3 分享、4 特别关注、5 互关 | `LiveInteractMessage` |
| `SUPER_CHAT_MESSAGE` | 醒目留言 | `id`、`uid`、`price`（元）、`message`、`time`（置顶秒数）、`start_time`/`end_time`、`background_bottom_color`、`user_info.uname`、`medal_info` | `LiveSuperChatMessage` |
| `GUARD_BUY` | 上舰 | `uid`、`username`、`guard_level`（1 总督 2 提督 3 舰长）、`num`、`price` | `LiveGuardBuyMessage` |
| `ONLINE_RANK_COUNT` | 高能榜人数 | `count`、`online_count` | `LiveOnlineCountMessage` |
| `WATCHED_CHANGE` | 本场看过人数 | `num`、`text_large`（「5135人看过」） | `LiveWatchedMessage` |
| `LIKE_INFO_V3_UPDATE` | 本场点赞数 | `click_count` | `LiveLikeCountMessage` |
| `LIVE` / `PREPARING` | 开播 / 下播 | `roomid` | `LiveStatusChangeMessage` |
| `ROOM_CHANGE` | 标题或分区变更 | `title`、`area_name`、`parent_area_name` | `LiveRoomChangeMessage` |
| `WARNING` / `CUT_OFF` | 警告 / 切断 | `msg` | `LiveModerationMessage` |
| `ENTRY_EFFECT`、`ONLINE_RANK_V3`（protobuf）、`RANK_CHANGED_V2`、`POPULAR_RANK_CHANGED`、`ROOM_REAL_TIME_MESSAGE_UPDATE`（粉丝数）、`DM_INTERACTION`（「N 人在投喂」类聚合）、`LIKE_INFO_V3_CLICK`、`STOP_LIVE_ROOM_LIST`、`LOG_IN_NOTICE` 等 | 其他 | — | 基类 `LiveMessage`，保留原始 JSON（`Raw`） |

#### 3.4.6 发送弹幕（推断，未实测）

`POST https://api.live.bilibili.com/msg/send`，表单：`roomid`、`msg`、`color`（十进制 RGB）、`fontsize=25`、`mode=1`、`rnd`（时间戳）、`bubble=0`、`csrf`、`csrf_token`（均为 `bili_jct`），需登录。常见失败：文本过长（普通用户 20 字，等级/大航海可更长）、频率过快、被禁言、房间开启了等级/粉丝牌限制。发送成功后自己的弹幕同样会从消息通道推回，界面应按 `rnd` 去重。

#### 3.4.7 人气与在线人数

- 卡片与房间信息里的 `online` 是「人气」，不是人数。
- 播放器里显示的人数用 `ONLINE_RANK_COUNT.online_count`（高能用户数）或 `WATCHED_CHANGE.text_large`（本场看过）。官方网页端标题栏显示「N人看过」。

### 3.5 回放与时移

不在本轮范围。直播回放（`/xlive/web-room/v1/videoService/GetOtherSliceList` 一类接口）只对开通了回放的主播存在，形态是点播；时移需要 HLS 的历史分片窗口，B 站网页端未提供。待直播播放稳定后再单独评估。

---

## 4. 页面与路由

### 4.1 播放请求的表达

`PlayerLaunchRequest(Bvid, Cid, Title, Cover)` 只能表达 UGC。建议改为带内容类型的请求，同时保留现有 UGC 构造方式，避免改动所有调用点：

```csharp
public enum PlayerContentKind { Ugc, PgcEpisode, LiveRoom }

public sealed record PlayerLaunchRequest(string Bvid, long Cid = 0, string? Title = null, string? Cover = null)
{
    public PlayerContentKind Kind { get; init; } = PlayerContentKind.Ugc;
    public long SeasonId { get; init; }      // PgcEpisode
    public long EpisodeId { get; init; }     // PgcEpisode；0 表示按观看进度或第一集
    public long RoomId { get; init; }        // LiveRoom

    public static PlayerLaunchRequest ForEpisode(long seasonId, long episodeId, string? title = null, string? cover = null);
    public static PlayerLaunchRequest ForLiveRoom(long roomId, string? title = null, string? cover = null);
}
```

- PGC：卡片只有 `season_id` 时 `EpisodeId = 0`，详情加载后按 `user_status.progress.last_ep_id` 续播，没有进度则播第一集正片；搜索结果带 `ep_id` 时直接定位。
- `MediaCardItem` 需要携带 `SeasonId` / `RoomId`，`HomeCardFactory.OpenLink` 改为按类型调用 `PlayerWindowManager.Open`（或直播窗口，见 4.2），无法识别的链接仍走浏览器。
- 历史与收藏：`LibraryApi` 放开 `business == pgc`（带 `epid`/`season_id`）与 `live`（带房间号）条目，卡片点击生成对应请求。

### 4.2 直播是否复用播放器窗口

建议**不复用** `PlayerWindow` 与 `PlaybackController`，另建直播间窗口，复用底层组件：

- 可复用：`MpvPlayer`（换直播选项）、`VideoSurface`、`DanmakuLayer`/`DanmakuRasterizer`/`DanmakuLayout`（弹幕渲染，输入从分段拉取改为实时推送）、标题栏与窗口管理（`PlayerNativeMethods`）。
- 不复用：`PlaybackController` 的 DASH 多轨、CDN 选择、画质无缝切换、时长/进度逻辑；控制栏（无进度条、无倍速，增加刷新、线路、画质）。
- 依据：官方客户端在多窗口模式下「播放、直播间、内置浏览器各自使用独立窗口」（`03-player-window.md` 设置项）；直播与点播可同时打开（边看番边挂直播）是常见用法；单一持久窗口里切换两套控制栏与状态机，改动面会落到并行开发中的 `PlayerWindow`/`PlaybackController`。是否允许多个直播间同时打开，见第 6 节。

### 4.3 右侧面板的信息结构

| 区块 | UGC（现状） | PGC 分集 | 直播间 |
| --- | --- | --- | --- |
| 头部 | UP 主头像、粉丝、关注 | 剧集封面、标题、评分、「追番/追剧」按钮、追番数、更新说明 | 主播头像、粉丝、关注、房间标题、分区、本场看过/高能人数 |
| 主体 | 简介、分 P、合集、相关推荐；tab「评论」 | 选集网格（正片）+ 分区 tab（预告、花絮…）+ 其他季；简介（`evaluate`、`styles`、`areas`、出品）；相关推荐（`/pgc/season/web/related/recommend`）；评论（分集 `aid`，番剧无 tab 栏，`03-player-window.md` 评论节） | 实时弹幕列表（含礼物、醒目留言、进场等可配置项）+ 弹幕输入框 |
| 交互 | 点赞、投币、收藏、分享、缓存 | 点赞、投币（分集 `aid`）、追番、分享、缓存（受 `rights`） | 关注、分享；送礼与醒目留言为产品决策 |

### 4.4 与 `IPlayerDetailSource` 的衔接

- `GetDetailAsync(PlayerLaunchRequest)` 的入参已是请求本身，可按 `Kind` 分派；但返回的 `VideoDetail` 是 UGC 形状（`Owner`、`Parts`、`Copyright`）。建议新增与之并列的 `PgcSeasonDetail`（包装 `PgcSeason` + 当前分集），由 `PlayerViewModel` 在 PGC 模式下持有；`VideoDetail` 仍为当前分集生成一份（`Bvid`/`Aid` = 分集稿件，`Parts` = 正片列表），使评论、点赞投币、弹幕等按 `aid`/`cid` 工作的部分不改。
- `GetRelatedAsync(string bvid)` 需要改为接收请求或 season id；评论相关三个方法以 `aid` 为参数，PGC 直接复用。
- 直播间窗口使用独立的 `ILiveRoomSource`（房间信息、取流、消息通道），不进入 `IPlayerDetailSource`。

---

## 5. 分阶段排期

工作量以一名熟悉本仓库的开发者人日估算。

| 阶段 | 范围 | 涉及的类 | 完成标准 | 风险与依赖 | 量级 |
| --- | --- | --- | --- | --- | --- |
| **1. 网络与协议层（本轮，已完成）** | season 详情（season_id / ep_id）、观看者状态、分集取流（映射为 `PlayUrlInfo`）、直播房间状态/信息、取流、弹幕服务器；直播消息通道客户端与封包编解码；无界面验证 | `PgcApi`、`LiveApi`、`PgcPlaybackModels`、`LivePlaybackModels`、`Live/LivePacket`、`LiveMessageClient`、`LiveMessageParser`、`LiveMessages`；`Network.Smoke pgc-live`、`Media.Smoke pgc-probe / live-probe` | 离线断言全部通过；匿名与登录只读调用通过；libmpv 解出 PGC DASH 与直播 FLV/HLS 的画面与声音 | 已知限制见 2.3.5、3.4.4 | 已完成 |
| **2. 播放器接入 PGC（单集）** | `PlayerLaunchRequest` 增加内容类型；`PlaybackController` 按类型取流与重取（`StartAsync`/`ReloadStreams`/`ReloadExpiredPlayUrl`/`OnPlaybackError`）；试看片段的进度与片尾引导；不可播提示；首页/搜索/排行榜的番剧卡改为原生打开 | `PlayerLaunchRequest`、`PlaybackController`、`PlayerViewModel`、`HomeCardFactory`、`MediaCardItem`、`SearchPage`、新增 `PgcPlayerDetailSource` | 免费集整集播放、画质切换、CDN 选择与 UGC 一致；会员集未登录时播放试看并在末尾停下；`AREA_LIMIT` 显示提示；弹幕与评论正常 | 依赖本轮并行改动合并后的 `PlayerWindow`/`PlaybackController`；需先定 4.1 的请求形态 | 4–6 |
| **3. 选集、追番与进度** | 右侧面板 PGC 形态（选集网格、分区 tab、其他季、追番按钮）；自动下一集规则；跳过头尾；PGC 心跳上报；「我的追番/追剧」列表与首页按钮；历史与收藏放开 PGC 条目 | `PlayerRightPanel`、`WatchProgressReporter`（或新增 `PgcHeartbeatReporter`）、`InteractionApi`（心跳、追番）、`LibraryApi`、`MineFavoriteTab`、`HomeBangumiPage`/`HomePgcPage` | 续播定位到上次的集与位置；网页端历史显示「看到第 N 话」；追番状态与网页端一致 | 心跳与追番为写接口，需用测试账号验证；面板布局需补 `03-player-window.md` 中番剧形态的实测规格 | 5–7 |
| **4. 直播播放** | 直播间窗口（画面、控制栏：播放/暂停、刷新、画质、线路、音量、全屏）；房间信息头；取流与线路切换、断流重连、下播状态；首页直播卡、历史中的直播条目进入直播间 | 新增 `LiveRoomWindow`、`LivePlaybackController`、`ILiveRoomSource`；`MpvPlayer`（直播选项）、`VideoSurface`；`HomeCardFactory` | FLV 首帧 ≤ 1.5 s；拔网线 10 s 后自动恢复；下播显示「主播已下播」并在重新开播时自动恢复；画质切换 ≤ 2 s | 4.2 窗口方案需确认；登录后的画质上限、国内线路请求头需复测 | 5–7 |
| **5. 直播弹幕渲染与互动** | 消息通道接入窗口生命周期；实时弹幕上屏（复用 `DanmakuLayer`，输入改为推送队列，限流与合并）；右侧实时弹幕列表；发送弹幕；人数显示；（按产品决策）礼物、醒目留言、进场的展示 | `LiveMessageClient`、`DanmakuController`（拆出推送模式）、`DanmakuLayer`、直播间右侧面板、新增 `LiveApi.SendDanmakuAsync` | 连续 30 分钟无断线漏连；每秒 50 条以上弹幕时界面不掉帧；登录后显示完整昵称；发送的弹幕回显不重复 | 消息体量大的房间需要合并与丢弃策略；`SEND_GIFT_V2` 总价字段按样本推断，需更多样本 | 5–8 |
| **6. 收尾与扩展** | PGC 离线缓存（权限、按季归组）；直播卡悬停预览；DRM 内容处理；直播回放评估 | `DownloadManager`、`DownloadActionHandlers`、`VideoCardPreview` | 可缓存的番剧能下载并在「我的缓存」中按季显示 | 版权规则以接口 `rights` 为准 | 3–5 |

阶段 2 与阶段 4 在网络层之上互不依赖，可以并行；阶段 3 依赖阶段 2，阶段 5 依赖阶段 4。

---

## 6. 需要产品决策的问题

1. **地区限制内容**：大陆以外的用户打开 `AREA_LIMIT` 番剧时，是只提示「当前地区不可观看」，还是同时提供「在浏览器中打开」？首页与搜索是否预先隐藏这类卡片（只能逐集取流判断，成本高）？
2. **会员集与付费集**：未登录或非会员时，是播放 3/6 分钟试看再引导，还是直接显示引导不播？付费集（`status` 非 2/13）是否只做引导跳网页？
3. **DRM 内容**（`is_drm = true`）：原生无法播放，是否统一改为网页打开？
4. **直播窗口形态**：直播间是否使用独立窗口？是否允许同时打开多个直播间？与点播窗口能否同时播放（声音是否互斥）？
5. **直播互动展示**：送礼、醒目留言、上舰、进场提示、高能榜、点赞，哪些要显示、显示在画面上还是只在右侧列表？是否提供送礼（涉及付费，需另行评估）？
6. **未登录看直播**：未登录时昵称全部打码，是否在弹幕列表顶部提示登录？
7. **直播延迟与流畅的取舍**：是否默认启用追帧（约 1.5 s 缓冲，弱网更易卡），还是默认稳定优先（约 5 s 延迟）并提供开关？
8. **自动下一集**：番剧正片播完后是否自动播下一集？跨到会员集或下一季时如何处理？

---

## 7. 第一阶段接口一览

| 接口 | 返回 | 说明 |
| --- | --- | --- |
| `PgcApi.GetSeasonAsync(seasonId)` / `GetSeasonByEpisodeAsync(episodeId)` | `PgcSeason` | 正片、分区、其他季、权限、观看者状态；`FindEpisode(epId)` 在全部分区中查找 |
| `PgcApi.GetUserStatusAsync(seasonId)` | `PgcUserStatus` | 追番状态、付费、地区限制、观看进度 |
| `PgcApi.GetPlayUrlAsync(PgcPlayUrlRequest)` | `PgcPlayUrl` | `Stream` 为 `PlayUrlInfo`；`IsPreview`、`PlayableMilliseconds`、`Clips`、`EpisodeStatus`、`IsVipViewer`、观看进度；不可播抛 `PgcPlaybackDenied` |
| `LiveApi.GetRoomStatusAsync(roomId)` | `LiveRoomStatus` | 短号 → 长号、开播/隐藏/锁定/加密 |
| `LiveApi.GetRoomInfoAsync(roomId)` | `LiveRoomInfo` | 标题、分区、人气、粉丝、封面、关键帧、标签、开播时间 |
| `LiveApi.GetPlayInfoAsync(LivePlayRequest)` | `LivePlayInfo` | 全部协议/封装/编码的 `LiveStream`，每路的线路 URL 已拼好；`Find(protocol, format, codec)`；`ExpiresAt` |
| `LiveApi.GetDanmakuServerInfoAsync(roomId)` | `LiveDanmakuServerInfo` | 令牌与服务器（WBI 签名） |
| `LiveMessageClient.RunAsync(ct)` | 事件 `MessageReceived`、`PopularityReceived`、`StateChanged`、`MessageError` | 连接、认证、心跳、断线重连；事件在接收线程触发 |
| `LivePacketCodec.Encode` / `Decode` | `LivePacket` | 16 字节头封包，zlib / brotli 批量解包 |
| `LiveMessageParser.Parse(json)` | `LiveMessage` 及其强类型子类 | 未识别的 cmd 保留 `Raw` |

验证命令：

```
dotnet run --project src/BiliNative.Network.Smoke -- pgc-live [--login] [--season id] [--room id] [--listen seconds]
dotnet run --project src/BiliNative.Media.Smoke -p:Platform=x64 -- pgc-probe [--episode ep_id] [--seconds n]
dotnet run --project src/BiliNative.Media.Smoke -p:Platform=x64 -- live-probe [--room id] [--seconds n]
```

`--login` 只读取应用保存的登录（`%LOCALAPPDATA%\BiliNative\session.bin`），不写入任何文件；消息通道始终匿名连接。Media.Smoke 需要 `lib/libmpv/x64/libmpv-2.dll`。
