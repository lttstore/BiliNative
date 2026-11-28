# 01 · 设计规范与设计 Token

来源：哔哩哔哩官方 PC 客户端 1.17.6（Electron + Vite + Vue 3）`app.asar` 渲染层静态资源（`render/*.html`、`render/assets/*.css|*.js`）。所有尺寸为 CSS px，在 WinUI 3 中按 1 CSS px = 1 epx 使用。数值直接取自 CSS；标注「推断」的是根据命名、上下文或使用位置得出的结论。

样式体系由四层组成，加载顺序（`index.html`）为：

1. `index.ffdbab95.css`：`@bilibili/b-style` v3.6.7 原子类库（`--b_*` 变量、`flex_*`、`mt_*` 等）。
2. `style.dee15f74.css`：组件库 vui（`vui_button`、`vui_tabs`、`vui_dialog` 等，`--v_*` 变量）。
3. `theme-map.9fc6893b.css` + `index.137f5d84.css`（内含 b-style `theme.css`，即浅色 `:root` 与深色 `html.bili_dark` 色板）：语义变量与主窗口业务样式。
4. `global.084fa95c.css`：客户端全局覆盖（重定义字号/圆角/断点、滚动条、栅格、vui 覆盖），最后加载、优先级最高。

深色主题的切换方式：给 `<html>` 加 `bili_dark` class（启动时由 `window.biliBridgePc.callNativeSync("app/getTheme")` 决定），所有色板变量整体替换。Windows 下 `<html>` 还会带 `bili_app_win` class。

## 1. 路由表

### 1.1 主窗口（`index.html` → `index.265fb7f2.js`）

Vue Router，`createWebHashHistory()`，即 URL 形如 `index.html#/page/home/recommends`。根 `/` 和 `/page`、`/page/home` 都重定向到 `HomeRecommends`。`meta.isSubPage` 为 `true` 的页面在侧边栏显示可用的「返回」按钮（推断）。

| 完整 hash 路由 | 路由 name | 组件（`__name` / 文件） | 说明 |
| --- | --- | --- | --- |
| `#/` | Root | — | 重定向到 `HomeRecommends` |
| `#/page` | Page | `Layout`（内联于 index.265fb7f2.js） | 主布局：侧边栏 + header + 内容区；空子路由 `Page0` 重定向到 `HomeRecommends` |
| `#/page/home` | Home | `Home`（内联） | 首页容器，顶部 tab：直播 / 推荐 / 热门 / 追番 / 影视；空子路由 `Home0` 重定向到推荐 |
| `#/page/home/live` | HomeLive | `HomeLive.0a3fc561.js` | 首页 tab「直播」 |
| `#/page/home/recommends` | HomeRecommends | `HomeRecommends`（内联） | 首页 tab「推荐」（默认首页） |
| `#/page/home/hots` | HomeHots | `HomeHots.867f0056.js` | 首页 tab「热门」，重定向到 `HomeHotsAll`；二级 tab：综合热门 / 每周必看 / 入站必刷 / 排行榜 |
| `#/page/home/hots/all` | HomeHotsAll | `All.8148cb44.js` | 综合热门 |
| `#/page/home/hots/series` | HomeHotsSeries | `Series.a09cf873.js` | 每周必看 |
| `#/page/home/hots/precious` | HomeHotsPrecious | `Precious.e5fc64f9.js` | 入站必刷 |
| `#/page/home/hots/ranking` | HomeHotsRanking | `Ranking.ab46f3dc.js` | 排行榜 |
| `#/page/home/bangumi` | HomeBangumi | `index.2e7a96cd.js` | 首页 tab「追番」，重定向到 `HomeBangumiTab` |
| `#/page/home/bangumi/tab` | HomeBangumiTab | `Tab.b9dac185.js`（`Tab`） | 追番列表，`meta.isBangumi` |
| `#/page/home/bangumi/more` | HomeBangumiMore | `More.a3f51e3c.js` | 追番「更多」子页，`isSubPage`、`isBangumi` |
| `#/page/home/pgc` | HomePgc | `index.2e7a96cd.js` | 首页 tab「影视」，重定向到 `HomePgcTab` |
| `#/page/home/pgc/tab` | HomePgcTab | `Tab.fe0f0886.js`（`Tab`） | 影视列表，`meta.isPgc` |
| `#/page/home/pgc/more` | HomePgcMore | `More.a3f51e3c.js` | 影视「更多」子页，`isSubPage`、`isPgc` |
| `#/page/selected` | Selected | `SelectedNoop.205d7f57.js`（`SelectedNoop`） | 侧边栏「精选」；页面本体是常驻的竖屏播放层（`app_selected`），路由组件为空壳（推断） |
| `#/page/ugc-season` | UgcSeason | `UgcSeason.ca23f2f1.js` | 合集详情，`isSubPage` |
| `#/page/dynamic` | Dynamic | `Dynamic.3f65ee24.js` | 侧边栏「动态」 |
| `#/page/mine` | Mine | `Mine.05b751af.js` | 侧边栏「我的」，tab：历史记录 / 离线缓存 / 我的收藏 / 稍后再看；空子路由 `Mine0` 重定向到历史 |
| `#/page/mine/history` | MineHistory | `MineHistory.04ae5c89.js` | 历史记录 |
| `#/page/mine/download` | MineDownload | `MineDownload.27d4c9bb.js` | 离线缓存（下载） |
| `#/page/mine/favorite` | MineFavorite | `MineFavorite.0e4582ec.js` | 我的收藏 |
| `#/page/mine/watch-later` | MineWatchLater | `MineWatchLater.25a0460d.js` | 稍后再看 |
| `#/page/mine-download-collection` | MineDownloadCollection | `DownloadCollection.bfbc1ad7.js`（`DownloadCollection`） | 离线缓存的合集/多 P 详情，`isSubPage` |
| `#/page/favorite` | Favorite | `Favorite.0052db30.js` | 收藏夹详情，`isSubPage` |
| `#/page/space` | Space | `Space.893ffdd2.js` | 用户空间，`isSubPage` |
| `#/page/season-details` | SpaceSeasonDetails | `SeasonDetails.18959669.js` | 空间里的合集/系列详情，`isSubPage` |
| `#/page/settings` | Settings | `Settings.0e101951.js` | 设置，`isSubPage` |
| `#/page/bili-game` | BiliGame | `Game.81bfb124.js`（`Game`） | 游戏容器，`isSubPage`；空子路由 `Game0` 重定向到 `GameCenter` |
| `#/page/bili-game/game-center` | GameCenter | `GameCenter.175729d2.js` | 游戏中心（webview） |
| `#/page/bili-game/my-game` | MyGame | `MyGame.d225804a.js` | 我的游戏 |
| `#/following` | Following | `Following.bd8da33f.js` | 关注列表，`isSubPage`。注意 path 以 `/` 开头，是绝对路径，虽然声明在 `/page` 的 children 里，实际 URL 不带 `/page` |
| `#/follower` | Follower | `Follower.d92dbde5.js` | 粉丝列表，`isSubPage`，同上为绝对路径 |
| `#/page/search-page` | SearchPage | `SearchNoop.63320a1b.js`（`SearchNoop`） | 搜索占位路由，`isSubPage`；搜索结果由独立的 `search.html` 承载（推断） |

query 参数：页面之间通过 `router.push({name, query})` 传参，例如 `HomeHots` 带 `meta` 作为 query、`Space` 带 `mid`（推断，来自 `Un({page:"SpacePage",meta:{mid}})` 的跳转映射）。

### 1.2 搜索窗口（`search.html` → `search.466c9de2.js`）

同样是 hash 路由（`createWebHashHistory`）。

| 完整 hash 路由 | 路由 name | 组件 |
| --- | --- | --- |
| `#/` | Root | 重定向到 `Search` |
| `#/search` | Search | `Search`；空子路由 `Search0` 重定向到 `SearchAll` |
| `#/search/all` | SearchAll | `SearchAll`（综合） |
| `#/search/video` | SearchVideo | `SearchVideo` |
| `#/search/bangumi` | SearchBangumi | `SearchBangumi` |
| `#/search/pgc` | SearchPgc | `SearchPgc`（影视） |
| `#/search/live` | SearchLive | `SearchLive` |
| `#/search/article` | SearchArticle | `SearchArticle`（专栏） |
| `#/search/upuser` | SearchUpuser | `SearchUpuser`（用户） |

### 1.3 其他窗口

`player.html`（播放器窗口）、`universal.html`（客户端浏览器）、`login.html`、`bilipet.html`（桌面小助手）、`applog.html`、`tracker.html`、`failed.html` 没有使用 Vue Router，各自是单页。

### 1.4 主窗口快捷键（`index.265fb7f2.js` 全局 keydown，焦点不在输入框时）

| 键 | 行为 |
| --- | --- |
| `B` | 播放器窗口可见时切换到播放器 |
| `G` | 切换主窗口最大化 |
| `Z` | 聚焦直播间窗口 |
| `L` | 打开/聚焦客户端浏览器 |
| `P` | 显示桌面小助手 |
| 鼠标侧键（button 3/4） | 不导航：mouseup 后 200ms 内路由守卫 `beforeEach` 拒绝跳转，屏蔽 Chromium 默认的后退/前进 |

## 2. 颜色 Token

### 2.1 基础色板（`light.*.css` 的 `:root` / `dark.*.css` 的 `html.bili_dark`）

色阶 0→10 由浅到深（深色主题中整体反转：0 最深、10 最浅）。后缀 `_s` / `_t` / `_e` 在浅色下与基础值相同，只在深色下不同（推断：`_s` 为面/分割线用的抬升灰，`_t` 为文本/透明场景用，`_e` 为特殊抬升面，命名含义官方未注明）。


**Ga — 灰阶（中性色主轴：背景、文本、线条）**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Ga0` | `#F6F7F8` | `#0D0D0E` |
| `--Ga0_s` | `#F6F7F8` | `#1E2022` |
| `--Ga0_t` | `#F6F7F8` | `#1E2022` |
| `--Ga1` | `#F1F2F3` | `#000000` |
| `--Ga1_s` | `#F1F2F3` | `#232527` |
| `--Ga1_t` | `#F1F2F3` | `#232527` |
| `--Ga1_e` | `#F1F2F3` | `#232527` |
| `--Ga2` | `#E3E5E7` | `#2F3134` |
| `--Ga2_t` | `#E3E5E7` | `#2F3134` |
| `--Ga3` | `#C9CCD0` | `#46494D` |
| `--Ga3_t` | `#C9CCD0` | `#46494D` |
| `--Ga4` | `#AEB3B9` | `#5E6267` |
| `--Ga4_t` | `#AEB3B9` | `#5E6267` |
| `--Ga5` | `#9499A0` | `#757A81` |
| `--Ga5_t` | `#9499A0` | `#757A81` |
| `--Ga6` | `#797F87` | `#8B9097` |
| `--Ga6_t` | `#797F87` | `#8B9097` |
| `--Ga7` | `#61666D` | `#A2A7AE` |
| `--Ga7_t` | `#61666D` | `#A2A7AE` |
| `--Ga8` | `#484C53` | `#B9BDC2` |
| `--Ga8_t` | `#484C53` | `#B9BDC2` |
| `--Ga9` | `#2F3238` | `#D0D3D7` |
| `--Ga9_t` | `#2F3238` | `#D0D3D7` |
| `--Ga10` | `#18191C` | `#E7E9EB` |
| `--Ga10_t` | `#18191C` | `#E7E9EB` |
| `--Ga11` | `#FFFFFF` | `#242628` |
| `--Ga12` | `#F1F2F3` | `#1F2022` |

**Wh — 白（深色下反转为最深底色）**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Wh0` | `#FFFFFF` | `#17181A` |
| `--Wh0_t` | `#FFFFFF` | `#17181A` |

**Ba — 黑**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Ba0` | `#000000` | `#000000` |
| `--Ba0_s` | `#000000` | `#FFFFFF` |
| `--Ba0_t` | `#000000` | `#000000` |

**Pi — 粉（品牌粉，Pi5 为主色）**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Pi0` | `#FFF3F6` | `#26161C` |
| `--Pi1` | `#FFECF1` | `#2F1A22` |
| `--Pi2` | `#FFD9E4` | `#472030` |
| `--Pi3` | `#FFB3CA` | `#76304B` |
| `--Pi4` | `#FF8CB0` | `#A73E65` |
| `--Pi5` | `#FF6699` | `#D44E7D` |
| `--Pi5_t` | `#FF6699` | `#D44E7D` |
| `--Pi6` | `#E84B85` | `#DC6D94` |
| `--Pi7` | `#D03171` | `#E38CAA` |
| `--Pi8` | `#AD1C5B` | `#EBABC1` |
| `--Pi9` | `#771141` | `#F2CAD8` |
| `--Pi10` | `#3F0723` | `#FAE9EF` |

**Ma — 品红**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Ma0` | `#FEF3FC` | `#261525` |
| `--Ma1` | `#FDEBFA` | `#2E182D` |
| `--Ma2` | `#FBD7F4` | `#461C43` |
| `--Ma3` | `#F7AEEB` | `#72296C` |
| `--Ma4` | `#F286E2` | `#A13396` |
| `--Ma5` | `#EE5DDB` | `#CB41BB` |
| `--Ma6` | `#DA41CB` | `#D462C7` |
| `--Ma7` | `#C525BA` | `#DD83D3` |
| `--Ma8` | `#9B1797` | `#E6A4DE` |
| `--Ma9` | `#670F67` | `#EFC5EA` |
| `--Ma10` | `#330834` | `#F8E6F6` |

**Re — 红（警示/错误）**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Re0` | `#FEF3F2` | `#261314` |
| `--Re1` | `#FEECEA` | `#2E1617` |
| `--Re2` | `#FDD7D4` | `#471A1C` |
| `--Re3` | `#FCAFAA` | `#742728` |
| `--Re4` | `#FA857F` | `#A63131` |
| `--Re5` | `#F85A54` | `#D1403E` |
| `--Re6` | `#E23D3D` | `#D9615F` |
| `--Re7` | `#C9272C` | `#E18281` |
| `--Re8` | `#9F1922` | `#E9A3A2` |
| `--Re9` | `#710E18` | `#F1C5C4` |
| `--Re10` | `#3B060D` | `#F9E5E5` |

**Or — 橙（运营/推荐标签）**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Or0` | `#FFF6EE` | `#28180F` |
| `--Or1` | `#FFF0E3` | `#301B10` |
| `--Or2` | `#FFE1C7` | `#4A230E` |
| `--Or3` | `#FFC18F` | `#783610` |
| `--Or4` | `#FFA058` | `#A9490D` |
| `--Or5` | `#FF7F24` | `#D66011` |
| `--Or6` | `#E95B03` | `#DD7C3A` |
| `--Or7` | `#BB4100` | `#E49764` |
| `--Or8` | `#8D2D00` | `#EBB38D` |
| `--Or9` | `#5E1B00` | `#F2CEB6` |
| `--Or10` | `#2F0C00` | `#FAEADF` |

**Ye — 黄（付费/提示）**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Ye0` | `#FFFAEF` | `#2A1E0F` |
| `--Ye1` | `#FFF6E4` | `#342410` |
| `--Ye2` | `#FFEEC9` | `#4D300B` |
| `--Ye3` | `#FFDB93` | `#7C4C08` |
| `--Ye4` | `#FFC65D` | `#AD6800` |
| `--Ye5` | `#FFB027` | `#DB8700` |
| `--Ye6` | `#E58900` | `#E19C2C` |
| `--Ye7` | `#B76800` | `#E7B158` |
| `--Ye8` | `#8A4A00` | `#EEC584` |
| `--Ye9` | `#5B2E00` | `#F4DAB1` |
| `--Ye10` | `#2F1600` | `#FAEFDD` |

**Ly — 柠檬黄**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Ly0` | `#FFFCEC` | `#2A2310` |
| `--Ly1` | `#FFFADF` | `#332A11` |
| `--Ly2` | `#FFF5BF` | `#49390C` |
| `--Ly3` | `#FFEA80` | `#745909` |
| `--Ly4` | `#FFDC40` | `#A27C00` |
| `--Ly5` | `#FFCC00` | `#CCA000` |
| `--Ly6` | `#D5A300` | `#D5B02C` |
| `--Ly7` | `#AA7D00` | `#DEC158` |
| `--Ly8` | `#805A00` | `#E7D184` |
| `--Ly9` | `#553900` | `#EFE2B1` |
| `--Ly10` | `#2B1B00` | `#F8F2DD` |

**Lg — 黄绿**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Lg0` | `#F7FBEF` | `#19220F` |
| `--Lg1` | `#F2F9E4` | `#1E2911` |
| `--Lg2` | `#E3F2C8` | `#273C0E` |
| `--Lg3` | `#C7E691` | `#3C600F` |
| `--Lg4` | `#A9D95B` | `#50840B` |
| `--Lg5` | `#88CC24` | `#67A70E` |
| `--Lg6` | `#66B105` | `#81B638` |
| `--Lg7` | `#4E8E04` | `#9CC562` |
| `--Lg8` | `#376A03` | `#B6D58B` |
| `--Lg9` | `#224702` | `#D0E4B5` |
| `--Lg10` | `#102301` | `#EBF3DF` |

**Gr — 绿（成功）**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Gr0` | `#EFFBF3` | `#102017` |
| `--Gr1` | `#E4F8EA` | `#11271B` |
| `--Gr2` | `#CAF1D6` | `#123923` |
| `--Gr3` | `#95E4AF` | `#175C34` |
| `--Gr4` | `#5FD689` | `#198042` |
| `--Gr5` | `#2AC864` | `#1FA251` |
| `--Gr6` | `#0EB350` | `#46B26F` |
| `--Gr7` | `#089043` | `#6DC28D` |
| `--Gr8` | `#046E35` | `#93D2AB` |
| `--Gr9` | `#034926` | `#BAE2C9` |
| `--Gr10` | `#012414` | `#E1F3E8` |

**Cy — 青**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Cy0` | `#EDFBFB` | `#0C1F20` |
| `--Cy1` | `#E2F8F8` | `#0D2627` |
| `--Cy2` | `#C4EFF0` | `#093739` |
| `--Cy3` | `#89E1E1` | `#085B5C` |
| `--Cy4` | `#4FD3D1` | `#028080` |
| `--Cy5` | `#14C4BF` | `#03A29F` |
| `--Cy6` | `#02AAAA` | `#2FB2B0` |
| `--Cy7` | `#018488` | `#5AC2C0` |
| `--Cy8` | `#015F66` | `#86D2D1` |
| `--Cy9` | `#013D44` | `#B2E2E1` |
| `--Cy10` | `#001D22` | `#DDF3F3` |

**Lb — 天蓝（品牌蓝，Lb5 为主色，Lb6 为链接色）**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Lb0` | `#ECFAFE` | `#0A1B23` |
| `--Lb1` | `#DFF6FD` | `#0B202A` |
| `--Lb2` | `#BFEDFA` | `#082D40` |
| `--Lb3` | `#80DAF6` | `#064A69` |
| `--Lb4` | `#40C5F1` | `#006996` |
| `--Lb5` | `#00AEEC` | `#0087BD` |
| `--Lb6` | `#008AC5` | `#2C9CC8` |
| `--Lb7` | `#00699D` | `#58B1D4` |
| `--Lb8` | `#004B76` | `#84C5DF` |
| `--Lb9` | `#002F4F` | `#B1DBEB` |
| `--Lb10` | `#001627` | `#DDEFF6` |

**Bl — 蓝**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Bl0` | `#F3F5FF` | `#151826` |
| `--Bl1` | `#EBEFFF` | `#181C2F` |
| `--Bl2` | `#D7DFFF` | `#1F2748` |
| `--Bl3` | `#B0C1FF` | `#2E3C76` |
| `--Bl4` | `#88A4FF` | `#3B53A8` |
| `--Bl5` | `#6188FF` | `#4B6BD4` |
| `--Bl6` | `#4C6DE4` | `#6A85DB` |
| `--Bl7` | `#3752C8` | `#899EE3` |
| `--Bl8` | `#2136AC` | `#A9B8EA` |
| `--Bl9` | `#121F7F` | `#C8D2F2` |
| `--Bl10` | `#080D41` | `#E7EBF9` |

**Pu — 紫**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Pu0` | `#F9F4FF` | `#1D1628` |
| `--Pu1` | `#F6EDFF` | `#221A31` |
| `--Pu2` | `#EDDBFF` | `#31214C` |
| `--Pu3` | `#D8B6FF` | `#4E317D` |
| `--Pu4` | `#C392FF` | `#6D3FB1` |
| `--Pu5` | `#AC6DFF` | `#8C50E0` |
| `--Pu6` | `#8F56E4` | `#A06EE5` |
| `--Pu7` | `#723ECC` | `#B48DEB` |
| `--Pu8` | `#5627B3` | `#C8ABF0` |
| `--Pu9` | `#371683` | `#DBC9F5` |
| `--Pu10` | `#190A44` | `#F0E8FB` |

**Br — 棕**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Br0` | `#FAF8F6` | `#211D1B` |
| `--Br1` | `#F7F3F0` | `#282320` |
| `--Br2` | `#EFE7E0` | `#382F2A` |
| `--Br3` | `#E0CFC1` | `#59483F` |
| `--Br4` | `#D0B7A3` | `#7A6154` |
| `--Br5` | `#C19D84` | `#9A7C6A` |
| `--Br6` | `#A5816A` | `#AC9384` |
| `--Br7` | `#856553` | `#BDA99E` |
| `--Br8` | `#634A3E` | `#CEBFB7` |
| `--Br9` | `#423029` | `#E0D7D1` |
| `--Br10` | `#211815` | `#F2EEEB` |

**Si — 银灰**

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Si0` | `#F9FBFC` | `#212325` |
| `--Si1` | `#F5F7FA` | `#27292C` |
| `--Si2` | `#EBEFF4` | `#36393F` |
| `--Si3` | `#D7E0EA` | `#535962` |
| `--Si4` | `#C3D0DF` | `#6F7987` |
| `--Si5` | `#AFC0D5` | `#8C99AA` |
| `--Si6` | `#8D9FB9` | `#A0ABB9` |
| `--Si7` | `#6D7F9C` | `#B4BCC7` |
| `--Si8` | `#4D5D7C` | `#C8CED6` |
| `--Si9` | `#323D54` | `#DCE0E5` |
| `--Si10` | `#191E2B` | `#F0F2F4` |

**RGB 分量变量**（用于 `rgba(var(--x_rgb), a)`；注意浅色 `--Lb1_rgb`、`--Re5_rgb` 与对应十六进制值不一致，按原值照搬）

| 变量 | 浅色 | 深色 |
| --- | --- | --- |
| `--Pi5_rgb` | `255, 102, 153` | `212, 78, 125` |
| `--Pi1_rgb` | `255, 236, 241` | `47, 26, 34` |
| `--Lb5_rgb` | `0, 174, 236` | `0, 135, 189` |
| `--Lb1_rgb` | `11, 32, 42` | `11, 32, 42` |
| `--Re5_rgb` | `209, 64, 62` | `209, 64, 62` |
| `--Re1_rgb` | `254, 236, 234` | `46, 22, 23` |
| `--Gr5_rgb` | `42, 200, 100` | `31, 162, 81` |
| `--Gr1_rgb` | `228, 248, 234` | `17, 39, 27` |
| `--Or5_rgb` | `255, 127, 36` | `214, 96, 17` |
| `--Or1_rgb` | `255, 240, 227` | `48, 27, 16` |
| `--Ye5_rgb` | `255, 176, 39` | `219, 135, 0` |
| `--Ye1_rgb` | `255, 246, 228` | `52, 36, 16` |
| `--Wh0_rgb` | `255, 255, 255` | `23, 24, 26` |
| `--Ga0_rgb` | `246, 247, 248` | `13, 13, 14` |
| `--Ga1_rgb` | `241, 242, 243` | `0, 0, 0` |
| `--Ga11_rgb` | `255, 255, 255` | `36, 38, 40` |
| `--Ga12_rgb` | `241, 242, 243` | `31, 32, 34` |
| `--Wh0_u_rgb` | `255, 255, 255` | `255, 255, 255` |
| `--Ga10_rgb` | `24, 25, 28` | `231, 233, 235` |
| `--Ga7_rgb` | `97, 102, 109` | `162, 167, 174` |
| `--Ga5_rgb` | `148, 153, 160` | `117, 122, 129` |
| `--Ga3_rgb` | `201, 204, 208` | `70, 73, 77` |
| `--Lb6_rgb` | `0, 138, 197` | `44, 156, 200` |
| `--Ye6_rgb` | `229, 137, 0` | `225, 156, 44` |
| `--Ga1_s_rgb` | `241, 242, 243` | `35, 37, 39` |
| `--Ga2_rgb` | `227, 229, 231` | `47, 49, 52` |
| `--Ga0_s_rgb` | `246, 247, 248` | `30, 32, 34` |
| `--Ba0_rgb` | `0, 0, 0` | `0, 0, 0` |

### 2.2 语义变量（`theme-map.*.css`，组件只引用这一层）

语义变量本身不区分主题，通过引用基础色板随 `html.bili_dark` 切换。下表「浅色/深色」为解析后的最终值。

| 语义变量 | 引用 | 浅色 | 深色 | 用途（推断） |
| --- | --- | --- | --- | --- |
| `--brand_pink` | `var(--Pi5)` | `#FF6699` | `#D44E7D` | 品牌主色：选中态、主按钮、强调文字、hover 文字 |
| `--brand_pink_thin` | `var(--Pi1)` | `#FFECF1` | `#2F1A22` | 品牌粉浅底（粉色 plain 按钮 hover 底等） |
| `--brand_blue` | `var(--Lb5)` | `#00AEEC` | `#0087BD` | 品牌蓝：链接按钮、蓝色主按钮、vui 默认选中 |
| `--brand_blue_thin` | `var(--Lb1)` | `#DFF6FD` | `#0B202A` | 品牌蓝浅底 |
| `--stress_red` | `var(--Re5)` | `#F85A54` | `#D1403E` | 警示红（危险按钮、红点） |
| `--stress_red_thin` | `var(--Re1)` | `#FEECEA` | `#2E1617` | 警示红浅底 |
| `--success_green` | `var(--Gr5)` | `#2AC864` | `#1FA251` | 成功绿 |
| `--success_green_thin` | `var(--Gr1)` | `#E4F8EA` | `#11271B` | 成功绿浅底 |
| `--operate_orange` | `var(--Or5)` | `#FF7F24` | `#D66011` | 运营橙 |
| `--operate_orange_thin` | `var(--Or1)` | `#FFF0E3` | `#301B10` | 运营橙浅底 |
| `--pay_yellow` | `var(--Ye5)` | `#FFB027` | `#DB8700` | 付费黄（大会员等） |
| `--pay_yellow_thin` | `var(--Ye1)` | `#FFF6E4` | `#342410` | 付费黄浅底 |
| `--bg1` | `var(--Wh0)` | `#FFFFFF` | `#17181A` | 一级背景：主内容区、卡片底 |
| `--bg2` | `var(--Ga0)` | `#F6F7F8` | `#0D0D0E` | 二级背景 |
| `--bg3` | `var(--Ga1)` | `#F1F2F3` | `#000000` | 三级背景 |
| `--bg1_float` | `var(--Ga11)` | `#FFFFFF` | `#242628` | 浮层一级背景：对话框、下拉菜单、弹出面板 |
| `--bg2_float` | `var(--Ga12)` | `#F1F2F3` | `#1F2022` | 浮层二级背景 |
| `--text_white` | `var(--Wh0_u)` | `#FFFFFF` | `#FFFFFF` | 恒白文字（任何主题都为白，用于封面上的文字） |
| `--text1` | `var(--Ga10)` | `#18191C` | `#E7E9EB` | 一级文字：标题、正文 |
| `--text2` | `var(--Ga7)` | `#61666D` | `#A2A7AE` | 二级文字：次要说明、图标默认色 |
| `--text3` | `var(--Ga5)` | `#9499A0` | `#757A81` | 三级文字：辅助信息、占位符、UP 主行 |
| `--text4` | `var(--Ga3)` | `#C9CCD0` | `#46494D` | 四级文字：禁用/极弱 |
| `--text_link` | `var(--Lb6)` | `#008AC5` | `#2C9CC8` | 链接文字 |
| `--text_notice` | `var(--Ye6)` | `#E58900` | `#E19C2C` | 提示文字 |
| `--line_light` | `var(--Ga1_s)` | `#F1F2F3` | `#232527` | 浅分割线：窗口描边、header 底线、侧边栏底线 |
| `--line_regular` | `var(--Ga2)` | `#E3E5E7` | `#2F3134` | 常规分割线/边框：按钮、输入框、下拉边框 |
| `--line_bold` | `var(--Ga3)` | `#C9CCD0` | `#46494D` | 粗分割线 |
| `--graph_white` | `var(--Wh0_u)` | `#FFFFFF` | `#FFFFFF` | 恒白图形 |
| `--graph_bg_thin` | `var(--Ga0_s)` | `#F6F7F8` | `#1E2022` | 图形浅底：侧边栏背景、搜索历史 tag |
| `--graph_bg_regular` | `var(--Ga1_s)` | `#F1F2F3` | `#232527` | 图形常规底：封面占位、骨架屏、搜索框底 |
| `--graph_bg_thick` | `var(--Ga2)` | `#E3E5E7` | `#2F3134` | 图形深底：hover 背景（按钮、菜单项、窗口按钮） |
| `--graph_weak` | `var(--Ga3)` | `#C9CCD0` | `#46494D` | 弱图形（清除图标等） |
| `--graph_medium` | `var(--Ga5)` | `#9499A0` | `#757A81` | 中等图形 |
| `--graph_icon` | `var(--Ga7)` | `#61666D` | `#A2A7AE` | 图标色 |
| `--shadow` | `var(--Ba0)` | `#000000` | `#000000` | 阴影基色 |
| `--brand_pink_hover` | `var(--Pi4)` | `#FF8CB0` | `#A73E65` | 粉色按钮 hover |
| `--brand_pink_active` | `var(--Pi6)` | `#E84B85` | `#DC6D94` | 粉色按钮按下 |
| `--brand_pink_disabled` | `var(--Pi3)` | `#FFB3CA` | `#76304B` | 粉色按钮禁用 |
| `--brand_blue_hover` | `var(--Lb4)` | `#40C5F1` | `#006996` | 蓝色按钮 hover |
| `--brand_blue_active` | `var(--Lb6)` | `#008AC5` | `#2C9CC8` | 蓝色按钮按下 |
| `--brand_blue_disabled` | `var(--Lb3)` | `#80DAF6` | `#064A69` | 蓝色按钮禁用 |
| `--stress_red_hover` | `var(--Re4)` | `#FA857F` | `#A63131` | 红色按钮 hover |
| `--stress_red_active` | `var(--Re6)` | `#E23D3D` | `#D9615F` | 红色按钮按下 |
| `--stress_red_disabled` | `var(--Re3)` | `#FCAFAA` | `#742728` | 红色按钮禁用 |
| `--text_hover` | `var(--Ga6)` | `#797F87` | `#8B9097` | 文字 hover |
| `--text_active` | `var(--Ga7)` | `#61666D` | `#A2A7AE` | 文字按下 |
| `--text_disabled` | `var(--Ga3)` | `#C9CCD0` | `#46494D` | 文字禁用 |
| `--line_border` | `var(--Ga3)` | `#C9CCD0` | `#46494D` | 边框 |
| `--line_bolder_hover` | `var(--Ga2)` | `#E3E5E7` | `#2F3134` | 边框 hover |
| `--line_bolder_active` | `var(--Ga4)` | `#AEB3B9` | `#5E6267` | 边框按下 |
| `--line_bolder_disabled` | `var(--Ga1_s)` | `#F1F2F3` | `#232527` | 边框禁用 |

语义 RGB 变量（`--brand_pink_rgb` 等 30 个）与上表一一对应，引用 `--Xx_rgb`，取值见 2.1 的 RGB 表。


### 2.3 主题无关色（`--*_u`，theme-map 中定义，深色主题不覆盖）

`--Ga0_u` … `--Si10_u` 共 169 个，取值与 2.1 浅色列完全一致，用于必须保持浅色值的场景（例如 `--text_white: var(--Wh0_u)` 在深色下仍为 `#FFFFFF`，`.vui_dialog--mask` 背景 `var(--Ga10_u)` 恒为 `#18191C`）。在 WinUI 中可直接放进主题无关的 `ResourceDictionary`。


### 2.4 硬编码颜色（不走变量，两套主题相同）

| 色值 | 出处 | 用途 |
| --- | --- | --- |
| `#f04c49` | 侧边栏 `.msg-num` / `.msg-dot`、消息面板 `.num`、稍后再看计数、下载 tab 计数 | 未读数/计数红色角标 |
| `#f25d8e` | `.keyword`、`.suggest_high_light` | 搜索关键词高亮 |
| `#FB7299` | 分享面板「动态」图标、少量播放器/动态样式 | 旧版品牌粉（新组件统一用 `--brand_pink` = `#FF6699`） |
| `#2f3238e6` | `.base_toast`、`.bili-msg` | toast 底色（`#2F3238` 90%） |
| `rgba(51,51,51,.8)` | `.vui_toast` | vui toast 底色 |
| `#e40c0ccc` | `.bili-msg.error` | 错误提示底色 |
| `#0003` | `.vui_dialog--mask` | 对话框遮罩（被 App 覆盖为 `var(--Ga10_u)` + `opacity:.5`，即 `#18191C` 50%） |
| `#dcdfe6` | `.vui_switch-core` | 开关关闭态轨道 |
| `#18191ccc` | `.i_frame` | 内嵌 frame 遮罩 |

### 2.5 与 WinUI 的对应建议

- 基础色板放进 `ThemeDictionaries` 的 `Light` / `Dark`（键名沿用 `Ga0`…`Si10`），语义 token 用 `{ThemeResource}` 引用基础色板，组件只引用语义 token，这和 CSS 的两层结构一致。
- `--*_u` 主题无关色、2.4 的硬编码色放进普通 `ResourceDictionary`。
- 窗口底色 `--bg1`，侧边栏底色 `--graph_bg_thin`；深色下 `--bg1` = `#17181A`、`--graph_bg_thin` = `#1E2022`，而 `--Ga1`（`--bg3`）深色为纯黑 `#000000`。

## 3. 全局通用类（原子类）

客户端界面几乎全部由原子类拼装，WinUI 侧不需要逐个复刻，但需要知道它们代表的数值。

### 3.1 间距与尺寸刻度

| 变量 | 值 | 来源 |
| --- | --- | --- |
| `--xs` / `--sm` / `--md` / `--lg` / `--xl` / `--xxl` | 5 / 10 / 15 / 20 / 25 / 30 px | b-style |
| `--b_gutter` / `_sm` / `_md` / `_lg` | 16 / 12 / 20 / 30 px | global（覆盖 b-style 的 `_sm: 10px`） |
| `--v_xs` `--v_xsx` `--v_xxs` `--v_sm` `--v_smx` `--v_xsm` `--v_md` `--v_mdx` `--v_xmd` `--v_lg` `--v_lgx` `--v_xlg` `--v_xl` `--v_xlx` `--v_xxl` | 5 / 4 / 6 / 10 / 8 / 12 / 15 / 14 / 16 / 20 / 18 / 22 / 25 / 24 / 26 px | vui |
| `--v_height_xs` / `sm` / `md` / `lg` / `xl` | 16 / 24 / 32 / 40 / 48 px | vui 控件高度 |
| `--br_xs` / `sm` / `md` / `lg` / `xl` | 1300 / 1500 / 1700 / 1980 / 2200 px | global 断点（覆盖 b-style 的 550/800/1050/1300/1550） |

### 3.2 类名规则

| 类族 | 含义与取值 |
| --- | --- |
| `flex_start` / `flex_center` / `flex_end` / `flex_between` / `flex_around` | `display:flex; align-items:center;` + `justify-content` 分别为 `flex-start` / `center` / `flex-end` / `space-between` / `space-around` |
| `flex_col_start` / `_center` / `_end` / `_between` / `_around` | 同上，加 `flex-direction:column` |
| `flex_inline`、`flex_wrap`、`flex_nowrap`、`flex_auto` | `inline-flex`、`flex-wrap:wrap`、`nowrap`、`flex:auto` |
| `justify_*`、`items_*`、`content_*`、`self_*`、`order_*`、`row_reverse`、`col_reverse` | 对应 flex 单属性 |
| `d_block` / `d_inline` / `d_inline_block` / `d_flex` 等 | `display` |
| `p_relative` / `p_absolute` / `p_fixed` / `p_static` / `p_sticky`，`p_center`，`p_cover` | 定位；`p_center` = 绝对定位居中（`top/left:50%` + `translate(-50%,-50%)`），`p_cover` = 绝对定位铺满 |
| `t_* r_* b_* l_*`、`xy_0`、`x_0`、`y_0` | 偏移，取值 `0` / `auto` / `xs…xxl` / 数字 px |
| `w_* h_*`、`w_100`、`h_100`、`min_w_*`、`max_w_*` | 尺寸；`_100` 为 100% |
| `mg_* mx_* my_* mt_* mr_* mb_* ml_*` | 外边距：后缀 `xs…xxl` 取 3.1 刻度，纯数字为 px（`mt_1` = 1px，`mt_2` = 2px），`auto`、`0` |
| `pd_* px_* py_* pt_* pr_* pb_* pl_*` | 内边距，规则同上 |
| `mt_x40` `mt_x50` `mb_x40` `mb_x50` `pt_x40` `pt_x50` `pb_x40` `pb_x50` | global 扩展：40 / 50 px |
| `fs_1`…`fs_6` | 字号，见第 4 节；`fs_Nx` = 字号 + 1px，`fs_Nxx` = 字号 + 10px，`fs_4x` 在 global 中固定为 15px |
| `lh_xs` … `lh_xl` | 行高 1 / 1.25 / 1.5 / 1.75 / 2 |
| `fw_300` / `fw_400` / `fw_500` / `fw_bold`，`font_regular` / `font_medium` | 字重；`font_medium` 在鸿蒙字体模式下切换为 `HarmonyOS_Medium` |
| `b_ft_family`、`b_ft_none` | `b_ft_family` 强制使用 `--b_ft_family` 字体栈；`<body class="b_ft_none">` 用来关闭 b-style reset 对 body 的字体设置（客户端交给 vui 的 body 字体栈和 `data-font` 控制） |
| `b_text` | 文本基础类：`color: --b_text1`，`line-height: 1.25`；global 中非标题 `b_text` 行高 1.35、`margin: 5px 0` |
| `text1`…`text4`、`text_white`、`text_link`、`brand_pink`、`brand_blue` 等 | 文字颜色 = 对应语义 token（带 `!important`） |
| `bg_*`、`bc_*`（border-color）、`bd_*`、`bt_*`/`br_*`/`bb_*`/`bl_*`（`_1` = `1px solid --line_regular`）、`bw_*`、`bs_*` | 背景、边框 |
| `bd_radius` / `bd_radius_sm` / `_md` / `_lg` / `bd_radius_0` / `bd_radius_50` | 圆角 token |
| `u_select_none` / `u_select_auto` / `u_select_all`、`u_drag_none` / `u_drag_auto` | `user-select`、`-webkit-user-drag`（WinUI 中对应 `IsTextSelectionEnabled=False` 等） |
| `cs_pointer` / `cs_default` / `cs_auto` / `cs_not_allowed` | 光标 |
| `pe_none` / `pe_auto` | `pointer-events`（WinUI：`IsHitTestVisible`） |
| `ov_*` | overflow |
| `opacity_0` / `_1` / `_d25` / `_d50` / `_d75` | 透明度 |
| `ts_all_fast` / `ts_all` / `ts_all_slow` / `ts_none`，`tf_*` | `transition: all .2s` / `.5s` / `.8s`；缓动函数 |
| `scale_sm` / `_md` / `_lg` / `scale_nsm` 等 | `scale(1.05)` / `1.1` / `1.15` / `.95` |
| `hover_pink` | hover 时文字变 `--brand_pink` |
| `text_nowrap`、`text_center`、`text_ellipsis` | 文本排列；`text_ellipsis` 为单行省略（`display:block; overflow:hidden; white-space:nowrap; text-overflow:ellipsis`，global 追加 `width:auto; max-width:100%`） |
| `draggable` / `no_drag` | `-webkit-app-region: drag / no-drag`（窗口拖拽区，对应 WinUI 的标题栏拖拽区域） |
| `hide` / `show` / `visible` / `invisible` | 显示控制 |
| `row` + `col_*` / `col_{xs,sm,md,lg,xl}_*`，`gutter_0/sm/md/lg` | 栅格，见 6.4 |
| `to_hide_xs` … `to_hide_xl` | 窗口宽度小于对应断点（1299.9 / 1499.9 / 1699.9 / 1979.9 / 2199.9px）时隐藏 |
| `i_page_wrapper` / `i_page_content` / `i_wrapper` | 页面容器：`i_page_content` 为 `overflow-y: overlay` 的滚动区；`i_wrapper` 为 `max-width:1780px; padding:0 40px; margin:0 auto` |
| `page_scroller`、`no_scrollbar`、`auto_hide_scrollbar`、`scrollbar_sm` | 滚动条样式，见 6.14 |

## 4. 排版

### 4.1 字体

客户端**没有内置界面字体**。`render/` 下不存在 woff/ttf/otf 文件，`@font-face` 只有两处，且都是只含数字与少量符号的 base64 OTF：

| font-family | 定义位置 | 使用位置 |
| --- | --- | --- |
| `xx-bin-Bold`（CSS 中引用为 `xx-bin`） | `global.084fa95c.css` | 「我的」页左侧数据数字 `.mine-left .mine-data .mine-data-item span` |
| `RankingNumberFont` | `Ranking.26f6f731.css` | 排行榜卡片序号 `.ranking_card--badge` |

界面文字使用系统字体栈：

| 场景 | font-family | 字重 |
| --- | --- | --- |
| 默认（`style.dee15f74.css` 的 `body`；`--b_ft_family` 相同） | `-apple-system, BlinkMacSystemFont, Helvetica Neue, Helvetica, Arial, PingFang SC, Hiragino Sans GB, Microsoft YaHei, sans-serif` | 400 |
| 中粗标题：视频卡片标题、搜索面板标题与热搜序号、`font_medium` 等 | `PingFang SC, HarmonyOS_Medium, Helvetica Neue, Microsoft YaHei, sans-serif` | 500 |
| 上一行在 `@media (-webkit-max-device-pixel-ratio: 1)`（100% 缩放屏）下 | 回退为默认字体栈 | 500 |
| 「鸿蒙字体」模式：`html[data-font=harmonyos_font]` | 正文 `PingFang SC, HarmonyOS_Regular, Helvetica Neue, Microsoft YaHei, sans-serif`；中粗 `… HarmonyOS_Medium …`（均 `!important`） | 400 / 500 |
| Windows 下 `bili-comment` 评论组件（非鸿蒙模式） | `initial` | — |

字体的运行时逻辑（`index.265fb7f2.js` 启动代码）：仅在 Windows 下，主进程通过 `system/getFontsInfo` 返回一组样式表 URL，渲染层把它们插入为 `<link rel="stylesheet">`；再用 `config/getSystemFont().dataFont` 写入 `<html data-font>`。设置页提供「字体选择：（若字体显示异常，可切换为默认字体）」下拉。字体样式表的实际地址和可选项列表由主进程决定（主进程代码已混淆，静态无法读取），推断为在线加载的 HarmonyOS Sans。

在 Windows 上，默认字体栈的实际落点（推断）：`-apple-system`、`BlinkMacSystemFont`、`Helvetica Neue`、`Helvetica` 通常不存在，拉丁字母和数字落到 **Arial**，中文逐字回退到 **Microsoft YaHei**。WinUI 中可写成 `FontFamily="Arial, Microsoft YaHei"` 以获得相同的混排效果；鸿蒙模式下改为 `HarmonyOS Sans SC`（需自行随包分发或按需下载）。中粗标题栈在 Windows 上会落到 Microsoft YaHei，字重 500 在 YaHei 上没有对应字形，Chromium 会按 Regular 渲染（推断）。

### 4.2 字号 token

global 覆盖了 b-style 的字号（b-style 原值 20/18/16/14/12/10）：

| token | 值 | 典型用途 |
| --- | --- | --- |
| `--fs_1` | 24px | 页面大标题、`b_text` h1 |
| `--fs_2` | 18px | 区块标题（≥1980px 时 `i_card_title`） |
| `--fs_3` | 16px | 卡片区块标题 `i_card_title`（600）、tab 文字、对话框标题、搜索面板标题、`vui_button--lg` |
| `--fs_4` | 14px | 正文默认（body）、按钮、输入框、菜单项、toast |
| `--fs_4x` | 15px | 视频卡片标题、下载条目标题 |
| `--fs_5` | 13px | 卡片副标题（UP 主、日期）、数据条、二级 tab、`vui_button--sm` |
| `--fs_6` | 12px | 侧边栏文字标签、角标、标签、搜索历史 tag、辅助说明 |

CSS 中出现频次：12px（146）> 14px（129）> 13px（56）> 16px（49）> 15px（12）> 20px（9）> 18px（6）> 24px（4）。

### 4.3 行高与字重

- 行高 token：`--lh_xs` 1、`--lh_sm` 1.25（html/body 默认）、`--lh_md` 1.5、`--lh_lg` 1.75、`--lh_xl` 2。
- 常用固定行高：20px（14px 文字）、22px（15/16px 标题）、18px、16px（13px 副标题）、17px（12px 标签）、24px。
- 字重：400 正文；500 视频卡片标题、tab 文字、下载合集标题；600 对话框标题、`i_card_title`；700 `b`/`strong`、通知标题。

## 5. 形状与动效

### 5.1 圆角

| token | 值（global / vui） | 典型用途 |
| --- | --- | --- |
| `--b_radius_sm` / `--v_radius_sm` | 4px | 窗口按钮与 header 图标按钮、`vui_button--tab`、toast、搜索历史 tag、标签、对话框关闭按钮 |
| `--b_radius` / `--v_radius` | 6px | 视频封面、搜索框、按钮、输入框、骨架屏封面、文本域 |
| `--b_radius_md` / `--v_radius_md` | 8px | 下拉菜单、对话框、弹出面板、悬浮按钮、通知 |
| `--b_radius_lg` / `--v_radius_lg` | 10px | `vui_input--lg` |
| — | 50% / 100% | 头像、开关滑块 |
| — | 2px | 复选框、小角标 |
| — | 17px | `vui_button--round`（34px 高胶囊） |
| — | 16px | 下载卡片悬停「暂停/继续」胶囊按钮 |
| — | 1.5px | 3px 高进度条 |

### 5.2 阴影

| 值 | 用途 |
| --- | --- |
| `0 0 30px #0000001a`（即 `rgba(0,0,0,.1)`） | 绝大多数浮层：vui 下拉、对话框、更多菜单、下载条目菜单、游戏下载气泡、右下角悬浮按钮 |
| `0 10px 30px #0000001a` | 搜索建议面板 |
| `0 0 5px #00000026` | 侧边栏游戏下载进度小圆标 |
| `0 0 8px 0 var(--brand_pink)` + `2px solid var(--brand_pink)` | 手柄模式焦点框 `.gamepad-cursor` |
| b-style `--box_shadow` / `_sm` / `_md` / `_lg` | `0 1px 4px` / `0 2px 6px` / `0 3px 8px` / `0 4px 10px`，颜色均 `rgba(0,0,0,.2)`；客户端业务样式基本不用 |

WinUI 的 `ThemeShadow` 无法设定模糊半径和颜色，要 1:1 还原 30px 模糊、10% 黑的扩散阴影，需要用 Composition `DropShadow`（`BlurRadius=30`，`Opacity=0.1`，`Offset=0`）。

### 5.3 过渡与缓动

| 时长 / 曲线 | 用途 |
| --- | --- |
| `.2s`（默认 `ease`） | 主力 hover 过渡：按钮颜色/背景/边框（`vui_button` 的 `transition-property: color, background-color, border, transform`）、侧边栏图标颜色、菜单项背景、封面 hover 放大 `scale(1.05)`、搜索框 |
| `.2s linear` | 视频卡片标题颜色、UP 主颜色 |
| `.2s linear .2s` | 视频卡片封面数据条遮罩的显隐（延迟 .2s） |
| `.25s` | header 窗口按钮背景、`fade` 过渡（`opacity .25s`） |
| `.3s` | 下拉菜单 opacity、开关、通知、toast（`.3s linear`）、下载条目标题颜色 |
| `.3s ease-in-out` | 复选框、单选框 |
| `.3s cubic-bezier(.65,0,.35,1)` | 消息面板页面推入/返回（`translate(100%)` / `translate(-100px)`） |
| `.3s cubic-bezier(.55,0,.1,1)` | 路由切换 `slide-left` / `slide-right`（进入从 `translate3d(±100%,0,0)`、离开到 `translate3d(∓3%,0,0)`，同时 `opacity:0`） |
| `.35s ease` | tab 下划线滑块 |
| `.5s ease-in-out` | 悬浮「刷新」按钮图标旋转 720° |
| `.7s` | 下载/游戏下载进度条宽度 |
| `1.2s ease-in-out infinite` | 骨架屏扫光 `skeleton-loading` |

## 6. 核心组件

### 6.1 窗口与整体布局

| 元素 | 规格 |
| --- | --- |
| 窗口 | `body`：`border: 1px solid var(--line_light)`，背景 `--bg1`，`overflow:hidden` |
| 布局 | `.app_layout`：左侧边栏 + 右内容列（`.app_layout--content.flex_col`） |
| 侧边栏列 | `.app_layout--sidebar`：宽 64，高 `100vh`，背景 `--graph_bg_thin`，`border-bottom: 1px solid --line_light`，`u_select_none` |
| 内容列 | 宽 `calc(100% - 64px)`，高 `100vh`；header 下方 `.app_container`（`flex:1`，`overflow:hidden`） |
| 小窗模式 `body.bili_mini` | 隐藏侧边栏与 header，内容铺满 |
| 启动骨架 `#bili-skeleton` | 左 64 宽 `--graph_bg_thin` 条 + 右侧 75 高、底边 `1px --line_light` 的 header 条，两者都是拖拽区 |
| 启动闪屏 `#bili-splash` | 全窗 `--bg1` + 1px `--line_light` 描边，正中 bilibili 字标 300×138（viewBox `0 0 2240 1024`） |

### 6.2 侧边栏 `app_sidebar`（宽 64）

结构：`app_sidebar draggable flex_col_between py_xl text_center`，即上下内边距 25px、上组与下组两端对齐、整列可拖动窗口（每个 `li` 为 `no-drag`）。窗口高度 < 740px 时追加 `sidebar-short` 收紧间距。

上组（`app_sidebar--pages`）：

| 元素 | 规格 |
| --- | --- |
| 返回按钮 `.app_sidebar--pages-back` | 32×32，内边距 0，图标 22×22，`margin-bottom: 40px`（short：35px）；不可返回时 `.deactive`：颜色 `--text3`、透明背景、无边框、默认光标；过渡 `background .2s, color .2s` |
| 导航项 `.pages-item` | 首页 / 精选 / 动态 / 我的；项间距 `margin-bottom: 20px`（short：15px） |
| 导航图标 | 26×26，颜色 `--text2`，`transition: all .2s` |
| 导航文字 `.b_text.text3` | 12px，高 17，`margin-top: 4.5px`，颜色 `--text3` |
| hover / 选中（`router-link-active`） | 图标和文字都变为 `--brand_pink`（`!important`）；没有背景色变化 |

下组（`app_sidebar--settings`，自上而下：空间头像、游戏、投稿、消息、主题、设置；中间几项的顺序为推断）：

| 元素 | 规格 |
| --- | --- |
| 项间距 | `margin-bottom: 15px`（short：10px）；头像项额外 `pb_xs`（5px） |
| 图标 | 32×32，颜色 `--text2`，`transition: all .2s`；游戏图标宽 25；投稿图标 35×35；hover 变 `--brand_pink` |
| 头像 `.avatar` | 32×32 圆形，`border: 1px solid --line_light`，`margin-left: 1px` |
| 消息数角标 `.msg-num` | 高 16，最小宽 20，圆角 8，背景 `#f04c49`，白字 12px / 行高 12，内边距 `1px 4px`，`right: 6px; top: 0; translate(50%)`，`border: 1px solid --graph_bg_thin` |
| 消息红点 `.msg-dot` | 8×8，圆角 4，`#f04c49`，`right: 6px; top: 4px`，同样 1px `--graph_bg_thin` 描边 |
| 游戏红点 `.sidebar-game-dot` | 6×6，`--stress_red`，外圈 `2px solid --graph_bg_thin` |
| 消息激活 `.message .active` | `--brand_pink` |
| 游戏下载进度圆标 `.game-download-icon` | 22×22 圆，`right/top: -5px`，背景 `--bg2`，阴影 `0 0 5px #00000026`；`conic-gradient(--brand_pink 进度%, --bg2)`，内圈留 3px 环宽；图标 14×14 `--text2` |
| 游戏下载气泡 `.game-download-popover` | 固定于 `left: 74px`，宽 307，最高 330，`--bg1_float`，圆角 8，阴影 `0 0 30px #0000001a`；左侧 16×16 旋转 45° 小三角；内容内边距 `12px 0`，列表左右 12；游戏图标 52×52 圆角 12；进度条高 3 圆角 1.5（底 `--graph_bg_thick`、进度 `--brand_pink`） |

### 6.3 顶部 header（高 75）

| 元素 | 规格 |
| --- | --- |
| 容器 `.app_header--wrapper` | 高 75，左右内边距 40，`border-bottom: 1px solid --line_light`；整条为拖拽区（`.app_header--dragbar`）；精选页 `--selected` 时底边透明 |
| 窗口按钮区宽度变量 | `--win_btns_width: 180px`（精选页 212px），搜索框以它为右边距 |
| Logo `.app_header--left-logo` | 69×32，字标颜色 `--brand_pink`；容器 `mr_xl`（右 25px）、`mt_1`（上 1px）；游戏页换成 127×32 的「游戏」字标 |
| 顶部 tab 槽 `.header_slot` | `position: fixed; top: 0; left: 200px; height: 74px; width: calc(100% - 680px)`；页面通过 Teleport 把各自的 tab 放进来 |
| 首页 tab（`v-tabs`） | 直播 / 推荐 / 热门 / 追番 / 影视；属性 `active-pink`、`tabs-gutter=30`、`slider-width=18`、class `mt_xs`（上 5px） |
| tab 项 | 链接内边距 `10px 15px`（`tabs-gutter/2` 覆盖了默认的左右 24px）；文字 16px、字重 500、颜色 `--text1`（header 内强制），`margin-right: 0` |
| tab hover / 选中 | 文字 `--brand_pink` |
| tab 下划线 | 宽 18、高 3，`--brand_pink`，贴底；位移动画 `all .35s ease`；navbar 底部另有 4px 占位 |
| 右侧区 `.app_header--right` | `flex_end`；搜索框 → 分隔线 → 按钮组 |
| 分隔线 `.app_header--right-divider` | 1×16，`--line_regular`，`margin-left: 10px`，`mt_1` |
| 按钮组 `.app_header--right-btns` | `margin-right: -8px`，`no_drag` |
| 窗口按钮 `.right-btn-item` | 32×32，`margin-left: 10px`，圆角 4，`transition: all .25s`；hover 背景 `--graph_bg_thick`；关闭按钮没有单独的红色 hover |
| 窗口按钮图标 `.window-btn` | 32×32（图标本身绘制在 32 网格中），颜色 `--text2`；小窗按钮 `.icon-mini` 18×18；按钮依次为（可选）小窗、最小化、最大化/还原、关闭 |

搜索框 `.header_search`：

| 状态 | 规格 |
| --- | --- |
| 默认 | 绝对定位 `top: 20px; right: var(--win_btns_width)`，宽 300；背景与边框都是 `--graph_bg_regular`（1px），圆角 6，`transition: all .2s` |
| 内部 | `.header_search--ipt` 内边距 `8px 15px`；输入框高 18、行高 18、宽 `calc(100% - 40px)`、无边框透明底，占位符 `--text3`；总高 36（18 + 16 + 2） |
| 搜索图标 | 16×16，hover `--text2` |
| 清除按钮 | 22×22，`right: 40px`，`--text3`，`opacity: .6`，`translateY(-50%) scale(.72)`；hover `--text2` |
| hover | 背景 `--graph_bg_thick` |
| 激活 `.search_active` | 宽 430，`right: calc(50% - 247px)`（移到 header 中央），边框 `1px --brand_pink`，背景 `--bg1`；其后的 `.header_search--bg` 遮罩 opacity 0→1（`.2s`） |
| 下拉面板 `.search-panel` | `top: 40px`，宽为输入框宽 +2，`--bg1`，`1px --line_regular`（无上边），圆角 8，内边距 `13px 0 16px`，最小高 180、最大高 612，阴影 `0 10px 30px #0000001a` |
| 面板标题 | 16px / 24，字重 500，左右内边距 16；「清空」12px / 15 `--text3`，hover `--brand_blue` |
| 历史 tag | 高 30，内边距 `7px 10px 8px`，12px / 15，背景 `--graph_bg_thin`，圆角 4，右/下间距 10，文字最大宽 96 省略；hover 文字 `--brand_pink` 并在右上角（-6, -6）显示 16×16 删除钮 |
| 热搜项 | 高 38，左内边距 16；序号 15 宽、14px、`--text3`（前三名 `--text1`）、右距 7；文字 14px / 17；hover / 键盘选中背景 `--graph_bg_thick`；宽度 ≥ 422 时分两列，列间距 10 |
| 联想项 | 高 32，行高 32，14px，左右内边距 16，`margin-bottom: 4px`；hover 背景 `--graph_bg_thick`；命中词 `#f25d8e` |

### 6.4 网格与响应式列数

首页推荐、历史记录、稍后再看、离线缓存、缓存合集使用同一套栅格：

- 滚动容器：`.home_recommends.page_scroller.pt_xxl`（上内边距 30），内部 `.i_wrapper`：`max-width: 1780px; padding: 0 40px; margin: 0 auto`。
- 行：`.row.gutter_md` → `display:flex; flex-wrap:wrap; margin: 0 -10px`；每列左右内边距 10，即**列间距 20px**。
- 列：`col_3 col_sm_1_5`。`col_3` = 25%（4 列），`col_sm_1_5` 在 `@media (min-width: 1500px)` 下为 20%（5 列）。媒体查询按**窗口宽度**计算（含 64px 侧边栏）。

| 窗口宽度 | 列数 |
| --- | --- |
| < 1500px | 4 |
| ≥ 1500px | 5 |

- 行间距：首页卡片项 `pb_x40`（40px）；离线缓存 `mb_lg`（20px）；缓存合集 `mb_md`（15px）。
- JS 侧（`App.0950a46f.js` 中返回 `rowVideos` / `breakPoint` 的断点 hook）按内容区宽度（窗口宽 − 64）计算同一结论：宽度 < 1436（= 1500 − 64）时 `rowVideos = 4`，否则 5。推荐流首屏请求 30 条，之后每页 `rowVideos × 3` 条。断点常量 `xs 1300 / sm 1500 / md 1700 / lg 1920 / xl 2200 / xxl 2560`（容器版各减 64）。
- 视频卡片内部尺寸另有一组按窗口宽度的媒体查询（1367 / 1701 / 2560），见 6.5。

### 6.5 视频卡片 `bili-video-card`（`MoreFeedback.c884f104.css`）

卡片内部尺寸用 CSS 变量，随窗口宽度变化：

| 变量 | 默认 | 1367–1700px | 1701–2559px | ≥ 2560px |
| --- | --- | --- | --- | --- |
| `--title-font-size` | 15px | 15 | 15 | 16 |
| `--title-line-height` | 22px | 22 | 22 | 24 |
| `--subtitle-font-size` | 13px | 13 | 13 | 14 |
| `--subtitle-line-height` | 16px | 16 | 16 | 18 |
| `--info-margin-top` | 8px | 10 | 10 | 12 |
| `--avatar-size` | 36px | 36 | 36 | 40 |
| `--avatar-margin-right` | 8px | 8 | 8 | 12 |
| `--icon-size` | 18px | 18 | 18 | 20 |
| `--title-padding-right` | 16px | 16 | 24 | 24 |
| `--follow-icon-font-size` / `-line-height` | 12px / 17px | 同 | 同 | 同 |

| 部件 | 规格 |
| --- | --- |
| 封面 `.bili-video-card__image` | 圆角 6；占位 `--graph_bg_regular`；比例 16:9（`padding-top: 56.25%`）；图片 `object-fit: fill` 铺满 |
| 封面 hover | 带 `__image_hover-scale` 时 `scale(1.05)`（`.2s`）；首页推荐传入 `disable-scale`、`disable-frame`，**不放大、不显示帧预览** |
| 数据条 `.bili-video-card__stats` | 贴底，高 38，内边距 `16px 8px 6px`，下圆角 6；背景 `linear-gradient(180deg, rgba(0,0,0,0) 0%, rgba(0,0,0,.8) 100%)`；白字，字号 `--subtitle-font-size`、行高 `--icon-size`；左侧播放量、弹幕数，右侧时长 |
| 数据项 | 项右距 12；图标 `--icon-size` 见方、右距 2、白色；文字不换行 |
| 数据条遮罩显隐 | `.bili-video-card__mask` 默认显示，hover 封面时隐藏（`opacity/visibility`，`all .2s linear .2s`） |
| 付费/充电角标 | `top: 8px; right: 8px`，12px / 18，内边距 `0 5px`（充电：`3px 5px`），圆角 4，`--brand_pink` 底白字 |
| 信息区 `.bili-video-card__info` | `margin-top: var(--info-margin-top)`；最小高 `标题行高×2 + 副标题行高 + 4`（默认 64）；头像（有时显示）`--avatar-size` 圆形，右距 `--avatar-margin-right`，上 2 |
| 标题 `__info--tit` | 字号/行高见上表，**两行截断**（`-webkit-line-clamp: 2`，高 = 2 × 行高 = 44），`word-break: break-all`，颜色 `--text1`，字重 500（中粗字体栈），右内边距 `--title-padding-right`（首页再覆盖为 20）；hover `--brand_pink`（`color .2s linear`） |
| UP 主行 `__info--bottom` | `margin-top: 4px`，`--text3`，字号 `--subtitle-font-size`，行高与高度 `--subtitle-line-height`；UP 图标 16×16、右距 2；UP 名单行截断；hover `--brand_pink` |
| 推荐理由标签 `__info--icon-text` | 推荐流中：已关注 UP 显示「已关注」，否则显示接口 `rcmd_reason.content`（如「1.2万点赞」）。文字 `--Or5`、背景 `--Or1`（浅：`#FF7F24` / `#FFF0E3`；深：`#D66011` / `#301B10`），圆角 4，右距 4，12px，行高与高 17，内边距 `0 4px`，单行省略，默认光标 |
| 更多按钮 | `.video_card--more` 绝对定位右 0、上 1，仅卡片 hover 时显示；按钮 24×24 图标缩放 0.8333 → 20×20；`more_feedback--btn` 20×20 圆角 4，hover 背景 `--graph_bg_thick` |
| 更多菜单 `more_feedback--dropdown` | 宽 320，内边距 15，`--bg1_float`，`1px --line_regular`，圆角 8，阴影 `0 0 30px #0000001a`；反馈选项两列（各 `50% - 3px`，上距 5） |
| 广告卡片 `picture-ad-card` | 同一套变量，数据条位置换成右下角「广告」（13px，`bottom: 6px; right: 8px`） |

### 6.6 骨架屏

| 元素 | 规格 |
| --- | --- |
| 卡片骨架 `__skeleton--cover` | `padding-top: 56.25%`，圆角 6，`--graph_bg_regular` |
| 头像 `__skeleton--face` | `--avatar-size` 圆形，`margin-top: 2px`，右距 `--avatar-margin-right` |
| 标题行 `__skeleton--text` | 宽 94%（第二行 `.short` 72%），高 `--title-line-height - 4`（18），圆角 4，下距 4 |
| 副标题行 `__skeleton--light` | 上距 8，宽 50%，高 `--subtitle-line-height`（16），圆角 4 |
| 扫光动画 | `background: linear-gradient(-45deg, --graph_bg_regular 25%, --bg1 45%, --graph_bg_regular 65%)`，`background-size: 400% 100%`，`animation: skeleton-loading 1.2s ease-in-out infinite`（`background-position` 100% 50% → 0 50%） |
| 通用 `.bili-skeleton` | 同一扫光渐变 + 圆角 4 |
| 启动骨架 | 见 6.1 |

### 6.7 按钮 `vui_button`

尺寸：

| 变体 | 高 | 水平内边距 | 字号 | 圆角 |
| --- | --- | --- | --- | --- |
| 默认 | 34 | 15 | 14 | 6 |
| `--sm` | 24 | 10 | 13 | 6 |
| `--lg` | 40 | 20 | 16 | 6 |
| `--text` / `--link` / `--tab` | 32 | 15 | 14 | 6（`--tab` 由 global 改为 4） |
| `--round` | — | — | — | 17 |
| `.i_button_more` | 34 | 10 | 14 | — |
| 对话框按钮 | 32（`i_dialog` 内 30） | — | — | 宽 130（`i_dialog` 最小宽 125） |

通用：`line-height: 1`，不换行，不可选中；`transition: color, background-color, border, transform .2s`；`--active-shrink:active` 时 `scale(.95)`；禁用 `cursor: not-allowed`。

颜色（文字 / 背景 / 边框）：

| 变体 | 默认 | hover | active / 选中 | disabled |
| --- | --- | --- | --- | --- |
| 默认 | `text1` / `bg1_float` / `1px line_regular` | `text1` / `graph_bg_thick` / 同 | 同 hover | `text_disabled` / `bg1_float` / `line_bolder_disabled` |
| `--text` | `text1` / `bg1` / 无 | `text1` / `graph_bg_thick` | 同 hover | `text_disabled` / `bg1` |
| `--link` | `brand_blue` / `bg1` / 无 | `brand_blue` / `brand_blue_thin` | 同 hover | `text_disabled` |
| `--tab` | `text2`（global 改为 `text1`） / `bg1` | `brand_blue` / `bg1` | `brand_blue` / `brand_blue_thin` | `text_disabled` |
| `--pink` | `text_white` / `brand_pink` / 同色边 | `brand_pink_hover` | `brand_pink_active` | `brand_pink_disabled` |
| `--pink --plain` | `brand_pink` / 透明 / `brand_pink` | 背景 `brand_pink_thin` | 文字与边 `brand_pink_active`，背景 `brand_pink_thin` | — |
| `--blue` | `text_white` / `brand_blue` | `brand_blue_hover` | `brand_blue_active` | `brand_blue_disabled` |
| `--blue --plain` | `brand_blue` / 透明 / `brand_blue` | 背景 `brand_blue_thin` | `brand_blue_active` + `brand_blue_thin` 底 | — |
| `--danger` | `text_white` / `stress_red` | `stress_red_hover` | `stress_red_active` | `stress_red_disabled` |
| `--grey` | `text2` / `graph_bg_regular` / 无 | `graph_bg_thick` | 同 hover | `text_disabled` / `graph_bg_thin` |
| `--active-pink` | `text1` / `bg1` / `line_regular` | 文字与边 `brand_pink` | — | — |
| `--active-blue` | `text1` / `bg1` / `line_regular` | 文字与边 `brand_blue` | `text_white` / `brand_blue` | `text_disabled` |

右下角悬浮按钮 `.fixed_buttons--wrapper-btns button`：宽 44，最小高 44，内边距 `4px 0`，上间距 6，12px / 1.25，圆角 8，阴影 `0 0 30px #0000001a`，文字 `--text1`；整组 `right: 20px; bottom: 30px`。

### 6.8 输入框

| 组件 | 规格 |
| --- | --- |
| `vui_input` | 高 32，行高 1.5，14px，圆角 6，左右内边距 8，`1px --line_regular`，背景 `--bg1`，文字 `--text1`，占位符 `--text3`；聚焦 `--focused` 边框 `--brand_pink`（global 覆盖 vui 默认的 `--brand_blue`）；对话框内背景 `--bg1_float` |
| `vui_input--sm` | 高 24，行高 1.25，13px，圆角 4 |
| `vui_input--lg` | 16px，圆角 10；原 CSS 把高度写成了 `var(--v_lh_lg)`、行高写成 `var(--v_height_lg)`（40px），高度取值无效，按 40 实现 |
| 文本域 `.bili_textarea` | 内边距 `8px 5px 0 10px`，边框色 `--Ga2`，圆角 6，背景 `--bg2`，12px / 14；hover 边框 `--brand_pink`；聚焦背景 `--bg1`；`transition: all .2s` |
| 下拉选择 `.dropdown_select--button` | 165×32，文字 `--text2`，内边距 `0 30px 0 10px`，左对齐；箭头 13×13 距右 10，展开时 `rotate(270deg)`（`.2s linear`） |

### 6.9 Tab

| 组件 | 规格 |
| --- | --- |
| `vui_tabs` 默认 | 链接内边距 `10px 24px`，16px；文字 `--text2`、字重 500、右距 4、`color .2s`；hover / 选中 `--brand_blue`（`--nav-pink` 时 `--brand_pink`）；禁用 `opacity: .6`；下划线贴底高 3、`--brand_blue`/`--brand_pink`、`all .35s ease`；数量徽标 `1px 6px`、圆角 8、12px、`--text2` 底 `--graph_bg_regular` |
| 顶部 header tab | 见 6.3 |
| 热门二级 tab `.home_hots--tabs` | 绝对定位 `left: 40px; top: 0`，下方 32px 占位 |
| 文本 tab（离线缓存 `.dl-tabs .tab`、缓存合集 `.tabs li`） | 13px，行高与高 30，右距 40，`--text3`；hover / 选中 `--brand_pink`；无下划线 |
| 消息面板 tab | 14px / 20，左距 40，底部 1px `--line_light` 分隔线 |

### 6.10 弹出菜单

| 组件 | 规格 |
| --- | --- |
| `vui_dropdown-content` | `--bg1_float`，`1px --line_regular`，圆角 8，阴影 `0 0 30px #0000001a`；进出场 `opacity .3s`；`z-index` 10000 |
| 操作列表（`.drop-down-list`、消息面板 `.option-list`） | 宽 142，内边距 `12px 0`，`--bg1_float`，圆角 8，同阴影，无边框；选项高 40，左内边距 27，14px `--text2`，hover 背景 `--graph_bg_thick`（`all .2s`） |
| 下拉选择内容 `.dropdown_select--content` | 内边距 `8px 0`，宽 240，最高 290；选项内边距 `8px 16px`；hover 与选中 `--graph_bg_thick`；标题 `--text2` 行高 20；描述 12px / 17 `--text3` |
| 视频卡片更多菜单 | 见 6.5 |

### 6.11 对话框 `vui_dialog`

| 部件 | 规格 |
| --- | --- |
| 遮罩 | 全屏，`z-index: 9999`；颜色 `#18191C`、`opacity: .5`（`App.4a352964.css` 覆盖） |
| 内容 | 居中，默认宽 520（组件 prop），`--bg1_float`，圆角 8，内边距 `32px 24px 24px`，`1px --line_regular`，阴影 `0 0 30px #0000001a`，14px `--text1` |
| 标题 | 16px / 22，字重 600，下距 24，不可选中 |
| 关闭按钮 | 22×22，`right: 24px; top: 20px`，图标 14×14 `#9499A0`（global 改为 `currentColor`）；`.i_dialog` 变体：32×32，`top/right: 8px`，内边距 4，圆角 4，hover 背景 `--graph_bg_thick` |
| 底部 | 居中，上距 24，高 32；按钮 130×32、右距 12；「取消」默认按钮，「确定」`vui_button--blue` |

### 6.12 Toast 与通知

| 组件 | 规格 |
| --- | --- |
| `.base_toast` | 固定在底部居中 `bottom: 120px`，高 36，内边距 `0 12px`，14px 白字，圆角 4，背景 `#2f3238e6`；进入从下方 20px、透明淡入，进出 `all .3s linear` |
| `.vui_toast` | 窗口正中（`--top` 时 `top: 100px`），行高 36，内边距 `0 12px`，白字，背景 `rgba(51,51,51,.8)`，圆角 4，`z-index: 99999` |
| `.bili-msg` | 内边距 `8px 12px`，14px 白字，圆角 4，背景 `#2f3238e6`（错误 `#e40c0ccc`）；出现 `all .3s`（上移 10px），消失 `.6s` |
| `vui_notification` | 宽 330，内边距 `10px 14px`，`--bg1_float`，`1px --graph_bg_regular`，圆角 8，距右/左 16；标题 16px / 24 字重 700 `--text1`；正文 `--text2`；关闭 14×14 位于 `top: 10px; right: 15px`；从侧边滑入（`translate(±100%)`，`.3s`） |

### 6.13 开关、复选框、单选

| 组件 | 规格 |
| --- | --- |
| `vui_switch` | 轨道 30×16，圆角 18；关闭 `#dcdfe6`，打开 `--brand_blue`；滑块 12×12 白色圆，距边 2，打开时 `left: 100%; margin-left: -14px`；背景与位移 `.3s`；禁用 `opacity: .6`；右侧文字 12px、左距 4 |
| `vui_checkbox` | 方框 14×14（`--large` 16，`--small` 12），圆角 2，`1px --line_regular`，底 `--bg1`；hover 边框变激活色；选中底和边 `--brand_blue`（`--pink` 变体 `--brand_pink`），对勾 4×8、2px 白线旋转 45°；半选为 8×2 横线；`all .3s ease-in-out`；禁用底 `--graph_bg_regular`、边 `--graph_bg_thick`；标签左右内边距 8 |
| `base_radio`（动态等业务） | 选中边框与底 `--brand_pink` |

### 6.14 滚动条

| 选择器 | 宽 | 滑块圆角 | 浅色滑块（常态 / hover / active） | 深色滑块 |
| --- | --- | --- | --- | --- |
| 全局 `::-webkit-scrollbar` | 8（横向高 0，即不显示横向滚动条） | 4 | `rgba(148,153,160,.3)` / `.4` / `.5` | `rgba(117,122,129,.3)` / `.4` / `.5` |
| `.page_scroller`（页面主滚动区） | 8 | 4 | `rgba(148,153,160,.5)` / `.6` / `.7` | `rgba(117,122,129,.5)` / `.6` / `.7` |
| `.scrollbar_sm` | 5 | 2 | 同全局 | 同全局 |
| `.no_scrollbar` / `.auto_hide_scrollbar:not(:hover)` | 隐藏 | — | — | — |

轨道透明；滚动区普遍使用 `overflow-y: overlay`（滚动条悬浮在内容上、不占布局宽度），WinUI 默认的 `ScrollViewer` 行为接近，但滑块样式需要自定义模板。滑块颜色就是 `--Ga5` 的 RGB（浅 `148,153,160`，深 `117,122,129`）。

### 6.15 空状态与错误页

| 组件 | 规格 |
| --- | --- |
| `.datastatus--empty` | 居中纵排；图片 280×158、`margin-top: -20%`；文字 14px `--text3`，上下距 20；按钮宽 140 |
| `NoData`（`App.0950a46f.js`） | 容器高 400（`size-sm` 280）；图 `empty.67f7a1c9.png` 宽 400（sm 280）；文案「今天真是寂寞如雪啊~」`mt_lg`（20）`--text3` |
| `NetError` | 容器高 400（sm 280）；图宽 360（sm 280）；文案「哎呀！好像加载失败了>.<」 |
| `NotFound` | `top: 52%` 居中，图宽 200（`net-error.8ba4a2c3.png`） |
| `.datastatus--error` | 高 300；文案 14px / 22 `--text3`，下距 12；图宽 200 |

### 6.16 下载相关

**`MineDownload`（离线缓存页，`#/page/mine/download`）**

| 部件 | 规格 |
| --- | --- |
| 顶栏 `.md-header` | `flex` 两端对齐，上距 11，高 30，左右内边距 40 |
| 状态 tab `.dl-tabs .tab` | 已下载 / 下载中（推断）；13px，行高与高 30，右距 40，`--text3`；hover / 选中 `--brand_pink` |
| tab 计数 `.count` | 20px 字、高 24、内边距 `2px 10px`、圆角 12、`#f04c49` 底白字，整体 `scale(.5)`（左对齐缩放），视觉效果为 10px 字、12 高的红色胶囊；左距 6 |
| 右侧操作 `.options .option` | 图标 `currentColor`、右距 4；文字 `--text2`，hover `--text1`；「播放全部」图标右距 5 |
| 操作下拉按钮 | `group-more-button` / `task-more-button` 宽 106，`task-num-button` 宽 140；颜色 `--text2`，hover `--text1`；对应菜单宽 140（`task-num-options` 180）；禁用项 `--text3`、`opacity: .4` |
| 内容区 | 栅格见 6.4，行间距 20；已下载上距 6（首行为合集时 20），下载中上距 6 |
| 分组排序对话框 | 每项 130×76、内边距 10、拖拽光标；缩略图圆角 8；标题条底部 `linear-gradient(to bottom, rgba(0,0,0,0), rgba(0,0,0,.6))` 白字 |

**`DownloadItem`（下载卡片）**

| 部件 | 规格 |
| --- | --- |
| 卡片 | 非合集项 `padding-top: 12px`（为合集卡片顶部的叠层留出同样高度） |
| 封面 `.cover` | 宽 100%，`aspect-ratio: 16/9`，圆角 6，占位 `#eee`（图片底 `--graph_bg_regular`），下距 8；`object-fit: cover`；外层 `.scale-wrapper` hover `scale(1.05)`（`.2s`） |
| 角标 `.badge` | `top/right: 8px`，高 20，13px / 13，内边距 `4px 6px`，`--brand_pink` 底白字，圆角 4 |
| 底部渐变 `.tapper` | 高 38，透明 → `rgba(0,0,0,.5)` 的 13 段缓动渐变 |
| 封面信息 `.cover-info` | `bottom: 6px`，高 16 / 行高 16，13px 白字，左右内边距 8；左侧文件大小图标 + 大小（`flex:1`） |
| hover 遮罩 `.hover-layer` | 圆角 6，`rgba(0,0,0,.7)`，`opacity .2s`；hover 时隐藏 `.hide-on-hover` 元素 |
| 遮罩「详情」`.to-detail` | `top: 10px; right: 8px`，13px 白字，图标 16×16；hover `--brand_pink` |
| 遮罩中央按钮 `.control-button` | 80×32，内边距 `6px 12px`，14px / 20 白字，背景 `rgba(255,255,255,.3)`，圆角 16；hover 背景 `--brand_pink` |
| 合集叠层 `.collection` | 高 12；`::before` 左右缩进 18、高 12、`--graph_bg_thick`；`::after` 左右缩进 9、高 7、`--graph_weak`；均上圆角 4 |
| 信息行 `.info` | 高 20，下距 6；右侧「更多」按钮 20×20、左距 6、圆角 4、hover `--graph_bg_thick`，图标 20×16 |
| 标题 `.info-title` | 15px，行高与高 20，单行截断，`--text1`，hover `--brand_pink`（`color .3s`） |
| UP 行 `.info-up` | 高 17；图标 16×17、右距 2；名字 13px / 17；均 `--text3`，hover `--brand_pink` |
| 下载中 | 状态文字 12px / 17 `--brand_pink`，下距 4；进度条高 3、圆角 1.5，底 `--graph_bg_regular`、进度 `--brand_pink`，宽度过渡 `.7s`，下距 10 |
| 更多菜单 `.drop-down-list` | 见 6.10 |

**`DownloadCollection`（缓存合集详情，`#/page/mine-download-collection`）**

| 部件 | 规格 |
| --- | --- |
| 头部 `.header` | 高 90，`flex`，下距 28 |
| 头部封面 | 160×90；底 `--graph_bg_regular` 圆角 4，图片圆角 6；上方合集叠层：高 12、`::before` 缩进 14 高 9 `--graph_bg_thick`、`::after` 缩进 8 高 5 `--graph_weak` |
| 头部角标 | `top/right: 6px`，高 18，12px / 18，内边距 `0 4px`，`--brand_pink` 底白字，圆角 2 |
| 头部渐变 / 计数 | 渐变高 30（同 DownloadItem 的 13 段渐变）；计数 `left: 8px; bottom: 6px`，12px / 16 白字 |
| 信息 `.info` | 左距 10；标题 14px / 16、字重 500、`--text1`、截断；副标题上距 10、12px / 14 `--text3` |
| 「播放全部」 | 上距 18，102×32，圆角 6，`--brand_pink` 底白字，hover `--Pi4`；图标右距 5 |
| tab | 高 30，下距 20；项 13px / 30、字重 400、右距 40、`--text3`，选中 `--brand_pink` |
| 列表 | 栅格见 6.4，行间距 15 |

## 7. 图标

### 7.1 来源

没有 iconfont，也没有 SVG sprite。图标分三类：

1. **Vue 组件内联 SVG**（主界面）：Vue 3 编译后的渲染函数，`createElementVNode("svg", {width, height, viewBox…}, [path…])`。共 38 个 JS 文件、234 处 svg 调用，去重后 221 种形状。主要在 `index.265fb7f2.js`（侧边栏、header、消息、动态）、`index.710e72db.js`（公共库：播放页工具栏、分享面板、动态卡片、小窗按钮）、`ico_max_exit.586e6f61.js`（窗口控制按钮、首页图标）、`MoreFeedback.7828baf3.js`（视频卡片）、`App.0950a46f.js`（右下角悬浮按钮）、`player.cd44df44.js`（播放页 Vue 部分）。绝大多数使用 `fill="currentColor"`，由 CSS `color` 着色。
2. **播放器内核 `lib/core.js`**（nano 播放器 4.9.73 的 webpack 包）：289 个 `svg-inline-loader` 形式的 SVG 字符串模块（去重 173 种），以及一张 184 项的命名图标表（`play`、`pause`、`volumeOff`、`dmSwitchOnPC` 等，其中 24 项引用的模块不在包内）。**控制栏的播放/暂停、全屏、网页全屏、宽屏、画中画、设置、音量 hover 实际是 Lottie 动画**（`lottie.loadAnimation`），静态 SVG 只是同名备用版。
3. **独立 svg 文件**（`render/assets/`）：`ic_rich_link` / `ic_rich_lottery` / `ic_rich_taobao` / `ic_rich_video` / `ic_rich_vote`（动态富文本行内图标）、`play.beac9f42.svg` / `tv.b0065fa8.svg` / `photo.253eb43a.svg`（分享卡片）、`ico_pinkerror.14bce570.svg`（动态图片上传失败），以及 CSS 中 2 个 `data:image/svg+xml`（表情面板翻页箭头）。这些不属于主界面与播放器常用图标，未导出。

### 7.2 图标清单

官方客户端中各图标的位置、用途、尺寸与着色方式。应用的图标由 `tools/gen_icons.py` 从 `tools/icons/svg` 中的 SVG 生成：导航、播放控制与工具栏操作使用实心图形，其余为圆角线条，线宽与下表各图标的原尺寸相称。分享面板的 QQ、QQ空间、微信、微博图标取自 [Simple Icons](https://simpleicons.org)（CC0 1.0）的品牌图形，置于品牌色圆底上；这些商标归各自所有者。下表的「文件名」沿用图标的命名，对应 `Icons.xaml` 中的 `Icon.<名称>` 键。

| 文件名 | 来源 | 用途 | 尺寸 / viewBox | 着色方式 |
| --- | --- | --- | --- | --- |
| `window-minimize.svg` | `ico_max_exit.586e6f61.js`（变量 j） | 窗口标题栏「最小化」（主窗口 / 播放器窗口共用） | 32×32 / `0 0 32 32` | currentColor |
| `window-maximize.svg` | `ico_max_exit.586e6f61.js`（变量 q） | 窗口标题栏「最大化」（未最大化时显示） | 32×32 / `0 0 32 32` | currentColor |
| `window-restore.svg` | `ico_max_exit.586e6f61.js`（变量 z） | 窗口标题栏「还原」（已最大化时显示） | 未指定 / `0 0 32 32` | currentColor |
| `window-close.svg` | `ico_max_exit.586e6f61.js`（变量 N） | 窗口标题栏「关闭」（主窗口 / 播放器窗口共用） | 32×32 / `0 0 32 32` | currentColor |
| `window-pin.svg` | `ico_pin.d96086e2.js`（变量 d） | 播放器窗口 / 小窗「置顶」，置顶状态下图标旋转 -45° | 32×32 / `0 0 32 32` | currentColor |
| `window-mini-mode.svg` | `index.710e72db.js`（IcoMini） | 「小窗模式（S）」按钮（主窗口精选页头部、播放器标题栏） | 未指定 / `0 0 21 18` | currentColor |
| `mini-player-exit.svg` | `index.710e72db.js`（IcoMiniEx） | 小窗播放器右上角操作按钮（class `app_mini_ico ico_close`；推断为退出小窗 / 返回完整播放器） | 32×32 / `0 0 32 32` | currentColor |
| `mini-player-prev.svg` | `player.cd44df44.js`（变量 jv） | 小窗播放器悬浮控制「多P，上一P（<）」 | 24×24 / `0 0 24 24` | currentColor |
| `mini-player-play.svg` | `index.710e72db.js`（VdPlays） | 小窗播放器悬浮控制「播放」（亦用于游戏下载「继续」） | 未指定 / `0 0 22 22` | currentColor |
| `mini-player-pause.svg` | `index.710e72db.js`（VdPauseS） | 小窗播放器悬浮控制「暂停」（亦用于游戏下载「暂停」） | 未指定 / `0 0 1024 1024` | currentColor |
| `mini-player-next.svg` | `player.cd44df44.js`（变量 Xv） | 小窗播放器悬浮控制「多P，下一P（>）」 | 24×24 / `0 0 24 24` | currentColor |
| `sidebar-back.svg` | `index.265fb7f2.js`（变量 Rc） | 侧边栏顶部「返回」按钮（子页面可返回时激活） | 未指定 / `0 0 1024 1024` | currentColor |
| `sidebar-home.svg` | `ico_max_exit.586e6f61.js`（变量 H） | 侧边栏「首页」；同一图标也用于播放器标题栏「回到主界面（A）」 | 26×26 / `0 0 26 26` | currentColor |
| `sidebar-selected.svg` | `index.265fb7f2.js`（变量 ov） | 侧边栏「精选」 | 26×26 / `0 0 26 26` | currentColor |
| `sidebar-dynamic.svg` | `index.265fb7f2.js`（变量 dv） | 侧边栏「动态」 | 26×26 / `0 0 26 26` | currentColor |
| `sidebar-mine.svg` | `index.265fb7f2.js`（变量 pv） | 侧边栏「我的」 | 26×26 / `0 0 26 26` | currentColor |
| `sidebar-game.svg` | `index.265fb7f2.js`（变量 Rv） | 侧边栏「游戏」入口（无运营图标时显示，选中时 brand_pink） | 24×24 / `0 0 24 24` | currentColor |
| `sidebar-game-download.svg` | `index.265fb7f2.js`（变量 l3） | 侧边栏游戏入口的下载进度图标（GameIconPopover，外圈为进度环） | 24×24 / `0 0 24 24` | currentColor |
| `sidebar-upload.svg` | `index.265fb7f2.js`（变量 xv） | 侧边栏「投稿」 | 32×32 / `0 0 32 32` | currentColor |
| `sidebar-message.svg` | `index.265fb7f2.js`（变量 Ev） | 侧边栏「消息」 | 32×32 / `0 0 32 32` | currentColor |
| `sidebar-theme-dark.svg` | `index.265fb7f2.js`（变量 Vv） | 侧边栏「主题」——浅色主题下显示，点击切到深色 | 32×32 / `0 0 32 32` | currentColor |
| `sidebar-theme-light.svg` | `index.265fb7f2.js`（变量 Kv） | 侧边栏「主题」——深色主题下显示，点击切到浅色 | 32×32 / `0 0 32 32` | currentColor |
| `sidebar-settings.svg` | `index.265fb7f2.js`（变量 Lc） | 侧边栏「设置」（选中时 brand_pink；消息面板右上角设置也用它） | 32×32 / `0 0 32 32` | currentColor |
| `header-logo.svg` | 本项目字标（Kaushan Script 字形轮廓 + 笔刷浪花） | 顶部 header 左侧 BiliNative 字标 | 133×36 / `125 60 4299 1160` | 硬编码 `#FF6699` 字身、`#00AEEC` 错位衬底 |
| `header-search.svg` | `index.265fb7f2.js`（变量 x4） | 顶部搜索框右侧搜索按钮（class `search-icon`） | 16×16 / `0 0 16 16` | currentColor |
| `header-search-clear.svg` | `index.265fb7f2.js`（变量 E4） | 顶部搜索框「清空输入」按钮（class `search-clear`） | 22×22 / `0 0 22 22` | currentColor |
| `header-search-keyboard.svg` | `index.265fb7f2.js`（变量 F4） | 顶部搜索框手柄虚拟键盘按钮（class `search-kb`，手柄模式下显示） | 24×24 / `0 0 24 24` | currentColor |
| `float-bilipet.svg` | `App.0950a46f.js`（变量 un） | 主界面右下角悬浮按钮「桌面小助手（P）」 | 24×24 / `0 0 24 24` | currentColor |
| `float-browser.svg` | `App.0950a46f.js`（变量 _n） | 右下角悬浮按钮「客户端浏览器（L）」 | 1024×1010 / `0 0 1024 1024` | currentColor |
| `float-go-live.svg` | `App.0950a46f.js`（变量 c0） | 右下角悬浮按钮「我要开播」 | 未指定 / `0 0 30 30` | 硬编码 `#ff6699`、`#ffffff`（原为 `var(--brand_pink)`→`#ff6699`、`var(--bg1)`→`#ffffff`，已取回退值） |
| `float-publish-dynamic.svg` | `App.0950a46f.js`（变量 nn） | 右下角悬浮按钮「发布动态」 | 24×24 / `0 0 24 24` | currentColor |
| `float-refresh.svg` | `App.0950a46f.js`（变量 pn） | 右下角悬浮按钮「刷新页面」 | 24×24 / `0 0 24 24` | currentColor |
| `float-back-to-top.svg` | `MoreFeedback.7828baf3.js`（变量 x4） | 右下角悬浮按钮「回到顶部」（评论区「回到顶部」也用它） | 未指定 / `0 0 15 8` | currentColor |
| `dialog-close.svg` | `theme-map.4a729cf1.js` | 通用对话框 VDialog 右上角关闭（class `*_dialog--close`） | 14×14 / `0 0 14 14` | 硬编码 `#9499A0` |
| `video-card-play-count.svg` | `MoreFeedback.7828baf3.js` | 视频卡片封面数据条「播放量」（VideoPlayCount） | 16×16 / `0 0 16 16` | 硬编码 `white` |
| `video-card-danmaku-count.svg` | `MoreFeedback.7828baf3.js` | 视频卡片封面数据条「弹幕数」（VideoDanmaku） | 16×16 / `0 0 16 16` | 硬编码 `white` |
| `video-card-duration.svg` | `MoreFeedback.7828baf3.js` | 视频卡片封面数据条时间信息（组件名 VideoPlayTime；推断为时长 / 发布时间） | 24×24 / `0 0 24 24` | 硬编码 `white` |
| `video-card-like-count.svg` | `MoreFeedback.7828baf3.js`（变量 r2） | 视频卡片「点赞数」小部件（WidgetAgree） | 未指定 / `0 0 17 16` | currentColor |
| `video-card-view-count.svg` | `MoreFeedback.7828baf3.js`（变量 ef） | 视频卡片「播放数」小部件（WidgetPlayCount，用于番剧 / 精简卡片） | 未指定 / `0 0 16 16` | currentColor |
| `video-card-up.svg` | `MoreFeedback.7828baf3.js`（变量 tf） | 视频卡片 UP 主名前的「UP」标识（WidgetUp） | 未指定 / `0 0 14 10.666` | currentColor |
| `video-card-watch-later.svg` | `MoreFeedback.7828baf3.js`（变量 x2） | 视频卡片悬停「稍后再看」按钮（WidgetWatchLater） | 未指定 / `0 0 200 200` | currentColor |
| `video-card-watch-later-added.svg` | `MoreFeedback.7828baf3.js`（变量 $2） | 视频卡片「已添加稍后再看」状态（WidgetWatchSave） | 未指定 / `0 0 200 200` | currentColor |
| `video-card-more.svg` | `MoreFeedback.7828baf3.js`（变量 R2） | 视频卡片右下角「更多 / 不感兴趣」菜单按钮（more_feedback--btn） | 24×24 / `0 0 24 24` | currentColor（原为 `var(--text2)`） |
| `dynamic-card-play-count.svg` | `index.710e72db.js`（IcoPlay） | 动态 / 视频卡片统计行「播放量」（IcoPlay，class `dynamic_card_archive--stats--icon`） | 16×17 / `0 0 16 17` | currentColor |
| `dynamic-card-danmaku-count.svg` | `index.710e72db.js`（IcoDanmaku） | 动态 / 视频卡片统计行「弹幕数」（IcoDanmaku） | 16×17 / `0 0 16 17` | currentColor |
| `list-play-all.svg` | `Favorite.0052db30.js` | 收藏夹 / 合集 / 空间视频列表「播放全部」按钮 | 10×14 / `0 0 10 14` | currentColor |
| `download-size.svg` | `DownloadItem.9d7169a3.js`（变量 L1） | 下载页条目封面上的「文件大小」标识（DownloadItem `cover-info`） | 16×16 / `0 0 16 16` | 未指定，继承 CSS `fill` |
| `common-delete.svg` | `delete.a98ee21e.js`（变量 l） | 删除按钮（delete 模块；用于历史记录、我的页、下载等列表） | 16×16 / `0 0 18 18` | 未指定，继承 CSS `fill` |
| `player-header-nav-arrow.svg` | `ico_max_exit.586e6f61.js`（变量 R） | 播放器标题栏「前一个 / 后一个」导航箭头（向左时镜像），评论区返回也用 | 9×14 / `0 0 9 14` | currentColor + 硬编码 `#fff` |
| `player-toolbar-like.svg` | `index.710e72db.js`（BarLike） | 播放页视频信息区工具栏「点赞」（BarLike） | 28×28 / `0 0 36 36` | 未指定，继承 CSS `fill` |
| `player-toolbar-coin.svg` | `index.710e72db.js`（BarCoin） | 播放页工具栏「投币」（BarCoin） | 28×28 / `0 0 28 28` | 未指定，继承 CSS `fill` |
| `player-toolbar-favorite.svg` | `index.710e72db.js`（BarFav） | 播放页工具栏「收藏」（BarFav） | 28×28 / `0 0 28 28` | 未指定，继承 CSS `fill` |
| `player-toolbar-share.svg` | `index.710e72db.js`（BarShare） | 播放页工具栏「分享」（BarShare） | 28×28 / `0 0 28 28` | 未指定，继承 CSS `fill` |
| `player-share-wechat.svg` | `index.710e72db.js`（ShareWeixin） | 分享面板「微信」（ShareWeixin） | 40×40 / `0 0 40 40` | 硬编码 `#57BB40`、`#fff` |
| `player-share-qq.svg` | `index.710e72db.js`（ShareQQ） | 分享面板「QQ」（ShareQQ） | 40×40 / `0 0 40 40` | 硬编码 `#4CA2E5`、`#fff` |
| `player-share-dynamic.svg` | `index.710e72db.js`（ShareDynmic） | 分享面板「动态」（ShareDynmic） | 40×40 / `0 0 40 40` | 硬编码 `#FB7299`、`#fff` |
| `player-share-qzone.svg` | `index.710e72db.js`（ShareQzone） | 分享面板「QQ 空间」（ShareQzone） | 40×40 / `0 0 40 40` | 硬编码 `#F4BF41`、`#fff` |
| `player-share-weibo.svg` | `index.710e72db.js`（ShareWeibo） | 分享面板「微博」（ShareWeibo） | 40×40 / `0 0 40 40` | 硬编码 `#DB4437`、`#fff` |
| `player-episode-view-grid.svg` | `player.cd44df44.js`（变量 ao） | 播放页选集列表视图切换按钮（宫格样式图标） | 24×24 / `0 0 24 24` | currentColor |
| `player-episode-view-list.svg` | `player.cd44df44.js`（变量 no） | 播放页选集列表视图切换按钮（列表样式图标） | 24×24 / `0 0 24 24` | currentColor |
| `playlist-order-sequential.svg` | `player.cd44df44.js`（变量 uo） | 播放列表 / 选集排序「顺序」（推断，按图标与状态值判断） | 24×24 / `0 0 24 24` | currentColor |
| `playlist-order-reverse.svg` | `player.cd44df44.js`（变量 lo） | 播放列表 / 选集排序「倒序」（推断） | 24×24 / `0 0 24 24` | currentColor |
| `playlist-order-shuffle.svg` | `player.cd44df44.js`（变量 Ok） | 播放列表播放顺序「随机」（推断） | 24×24 / `0 0 24 24` | currentColor |
| `player-play.svg` | `lib/core.js`（图标表 `play`，模块 33679） | 播放器内核图标表 `play`（控制栏播放；客户端控制栏实际为 Lottie 动画，此为静态版） | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-pause.svg` | `lib/core.js`（图标表 `pause`，模块 41256） | 播放器内核图标表 `pause`（控制栏暂停静态版） | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-center-play.svg` | `lib/core.js`（图标表 `tv_play`，模块 19570） | 画面中央「播放」大按钮（`play-pause-button`，图标表 `tv_play`） | 未指定 / `0 0 60 58` | 硬编码 `#fff` |
| `player-center-pause.svg` | `lib/core.js`（图标表 `tv_pause`，模块 34675） | 画面中央「暂停」状态图标（图标表 `tv_pause`） | 未指定 / `0 0 60 58` | 硬编码 `#fff` |
| `player-replay.svg` | `lib/core.js`（图标表 `replay`，模块 80563） | 播放结束「重播」 | 未指定 / `0 0 28 28` | 硬编码 `#fff` |
| `player-next.svg` | `lib/core.js`（图标表 `next`，模块 77561） | 控制栏「下一个」 | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-volume.svg` | `lib/core.js`（图标表 `volume`，模块 14753） | 控制栏「音量」（客户端里默认为悬停 Lottie 动画，此为静态版） | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-volume-muted.svg` | `lib/core.js`（图标表 `volumeOff`，模块 54347） | 控制栏「静音」 | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-fullscreen.svg` | `lib/core.js`（图标表 `fullscreen`，模块 38351） | 控制栏「全屏」静态版（实际为 Lottie） | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-fullscreen-exit.svg` | `lib/core.js`（图标表 `fullscreenOff`，模块 54372） | 控制栏「退出全屏」静态版 | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-webscreen-exit.svg` | `lib/core.js`（图标表 `fullpageOff`，模块 88961） | 控制栏「退出网页全屏」静态版（进入网页全屏图标在本包中缺失） | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-widescreen.svg` | `lib/core.js`（图标表 `widescreen`，模块 53185） | 控制栏「宽屏」静态版 | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-pip.svg` | `lib/core.js`（图标表 `pip`，模块 24223） | 控制栏「画中画」静态版 | 未指定 / `0 0 22 22` | 硬编码 `#E6E6E6` |
| `player-setting.svg` | `lib/core.js`（图标表 `setting`，模块 998） | 控制栏「设置」静态版 | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-danmaku-on.svg` | `lib/core.js`（图标表 `dmSwitchOnPC`，模块 34709） | 弹幕开关「开」（PC 样式，`bui-danmaku-switch-on`） | 未指定 / `0 0 24 24` | 硬编码 `#fff`、`#F69` |
| `player-danmaku-off.svg` | `lib/core.js`（图标表 `dmSwitchOffPC`，模块 33933） | 弹幕开关「关」（PC 样式） | 未指定 / `0 0 24 24` | 硬编码 `#fff` |
| `player-danmaku-setting.svg` | `lib/core.js`（图标表 `newDanmuSetting`，模块 47500） | 弹幕栏「弹幕设置」（PC_APP 渠道使用此图标） | 未指定 / `0 0 24 24` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-subtitle.svg` | `lib/core.js`（图标表 `subtitle`，模块 84203） | 控制栏「字幕」 | 未指定 / `0 0 24 24` | 硬编码 `#fff` |
| `player-loop-on.svg` | `lib/core.js`（图标表 `loopOn`，模块 73859） | 播放器内核图标表 `loopOn`（循环播放开启） | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-loop-off.svg` | `lib/core.js`（图标表 `loopOff`，模块 14164） | 播放器内核图标表 `loopOff`（循环播放关闭） | 未指定 / `0 0 22 22` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-aspect-lock.svg` | `lib/core.js`（图标表 `aspectOn`，模块 78089） | 控制栏「宽高比」——锁定宽高比 | 未指定 / `0 0 18 18` | 硬编码 `#fff` |
| `player-aspect-free.svg` | `lib/core.js`（图标表 `aspectOff`，模块 40762） | 控制栏「宽高比」——自由宽高比 | 未指定 / `0 0 18 18` | 硬编码 `#fff` |
| `player-rotate.svg` | `lib/core.js`（图标表 `rotate`，模块 11799） | 控制栏「旋转」 | 未指定 / `0 0 1024 1024` | 硬编码 `#fff` |
| `player-like.svg` | `lib/core.js`（图标表 `like`，模块 70612） | 播放器内核图标表 `like`（推断用于全屏顶部按钮 / 结束页点赞） | 未指定 / `0 0 24 24` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-liked.svg` | `lib/core.js`（图标表 `liked`，模块 46348） | 播放器内核图标表 `liked`（已点赞状态） | 未指定 / `0 0 20 20` | 硬编码 `#FFF` |
| `player-coin.svg` | `lib/core.js`（图标表 `coinNew`，模块 98546） | 播放器内核图标表 `coinNew`（推断用于结束页 / 互动视频投币） | 未指定 / `0 0 24 24` | currentColor |
| `player-favorite.svg` | `lib/core.js`（图标表 `collection`，模块 32798） | 播放器内核图标表 `collection`（推断用于结束页 / 互动视频收藏） | 未指定 / `0 0 24 24` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-share.svg` | `lib/core.js`（图标表 `share`，模块 87115） | 播放器内核图标表 `share`（推断用于全屏顶部按钮分享） | 未指定 / `0 0 28 28` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |
| `player-more.svg` | `lib/core.js`（图标表 `threePoint`，模块 61731） | 播放器内核图标表 `threePoint`（竖向三点「更多」） | 未指定 / `0 0 24 24` | 硬编码 `#fff` |
| `player-episode-playing.svg` | `lib/core.js`（图标表 `epPlaying`，模块 31928） | 选集菜单中「正在播放」标记 | 未指定 / `0 0 12 13` | 未指定，继承 CSS `fill`（播放器内为 `#fff`） |

## 8. 位图资源清单（png / gif）

文件位于 `render/assets/`（`lib/` 下两张为同名副本），此处只列清单，未拷贝。

| 文件 | 尺寸 | 大小 | 引用位置 | 用途 |
| --- | --- | --- | --- | --- |
| `loading.5a3d88cd.gif` | 72×72 | 7.5 KB | `MoreFeedback.7828baf3.js`、`search.466c9de2.js`、`index.c55b96b9.css`、`player.1fd08ea4.css`、`login.html` | 通用加载动画（列表加载更多、搜索、播放器、登录）；`lib/loading.gif` 为同一文件 |
| `loading.80be16aa.gif` | 475×480 | 68.8 KB | `Settings.0e101951.js` | 设置页「缓存设置」清理缓存时的加载动画 |
| `playing.6ee2164e.gif` | 80×80 | 11.4 KB | `playing.8170b3ef.js` | 「正在播放」动态指示（推断：右下角悬浮按钮与列表当前项） |
| `empty.67f7a1c9.png` | 560×316 | 55.9 KB | `App.0950a46f.js`（`NoData`） | 通用空状态「今天真是寂寞如雪啊~」 |
| `empty.118f95f1.png` | 560×316 | 65.7 KB | `index.265fb7f2.js` | 消息面板会话列表空状态（`.im-empty-img`） |
| `empty.4ce332fe.png` | 560×400 | 61.2 KB | `More.a3f51e3c.js` | 追番 / 影视「更多」页无数据 |
| `net_error.65668da4.png` | 560×316 | 61.5 KB | `btn_devtools.c65e5c56.js`、`failed.html`、`login.html` | 网络错误 / 页面加载失败；`lib/net_error.png` 为同一文件 |
| `net-error.8ba4a2c3.png` | 180×180 | 7.9 KB | `App.0950a46f.js`（`NotFound`） | 404 / 页面不存在 |
| `banned.aedb1ca4.png` | 560×560 | 15.4 KB | `Space.893ffdd2.js` | 用户空间「该账号封禁中」 |
| `im_unfollow.56ec5de4.png` | 80×80 | 6.5 KB | `index.265fb7f2.js` | 消息面板「未关注人消息」会话头像 |
| `22.53705d0c.png` / `33.1369c22e.png` | 4488×300 | 179 / 186 KB | `index.137f5d84.css`（`.app-cionpanel--select .coin-num-ani`） | 投币面板 2233 娘逐帧精灵图（24 帧 × 187px） |
| `22.24b2fa19.gif` / `33.43765961.gif` | 187×300 | 507 / 518 KB | `player.cd44df44.js` | 播放页投币面板「投 1 币 / 投 2 币」2233 动图 |
| `ic_play_tv.851bdd09.png` | 96×96 | 6.0 KB | `index.137f5d84.css`（`.dynamic_card_archive--play`） | 动态视频卡片中央播放按钮 |
| `bili_100.142ea65c.png` | 118×268 | 11.1 KB | `search.466c9de2.js` | 搜索结果用户卡片「百大 UP 主」标识 |
| `ranking_2nd.4b9d9fd6.png` / `ranking_3rd.a3f6cb7a.png` | 81×67 / 81×61 | 4.6 KB | `Ranking.26f6f731.css` | 排行榜第 2 / 第 3 名奖牌角标 |
| `limit_area.d2f613a9.png` | 175×154 | 10.8 KB | `player.cd44df44.js` | 播放页「地区限制」提示插图 |
| `limit_fly.52494370.png` | 180×180 | 40.6 KB | `player.cd44df44.js`（`OgvLimit`） | 播放页「无法观看本片」插图 |
| `vd_buyvip.776e72bf.png` | 560×460 | 118.5 KB | `player.cd44df44.js` | 播放页大会员购买引导插图 |
| `vd_bg.ea406fa7.png` | 760×2054 | 21.7 KB | `player.1fd08ea4.css` | 播放页背景纹理（推断） |

另有 `lib/svga/*.svga`（点赞、投币、收藏、三连等 SVGA 动画）和 `live2d/` 桌面小助手模型，属于动效资源，不在本清单范围内。
