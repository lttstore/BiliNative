# BiliNative

BiliNative 是一个用 WinUI 3 和 .NET 编写的哔哩哔哩 Windows 原生客户端，提供首页推荐、精选、动态、搜索、个人空间、视频播放（含弹幕与字幕）和离线缓存。

本项目是非官方的第三方客户端，与哔哩哔哩（上海宽娱数码科技有限公司）没有任何关联，也未获其认可。

![首页](assets/screenshots/home.jpg)

## 界面一览

### 首页

推荐、热门、直播、追番和影视分栏浏览，卡片显示播放量、弹幕数、时长和 UP 主。支持浅色与深色主题，左下角一键切换。

![深色主题的首页](assets/screenshots/home-dark.jpg)

### 精选

精选是一条连续播放的竖向视频流，打开即播，用右侧箭头或滚轮切到上一个、下一个视频，可以直接关注 UP 主、点赞。

![精选](assets/screenshots/selected.jpg)

### 播放

视频在独立的播放窗口中打开：左侧是播放器，右侧是简介、评论和相关推荐。播放器支持弹幕显示与发送、自动画质、倍速、字幕和全屏，窗口可以置顶或缩成小窗。

![播放页](assets/screenshots/player.jpg)

### 个人空间

在播放页点击 UP 主即可进入其个人空间，查看资料、投稿和动态，投稿可按最新发布、最多播放或最多收藏排序。

![个人空间](assets/screenshots/space.jpg)

### 设置

基础设置里可以选择 CDN 节点：默认按实测速度自动优选并在卡顿时切换，也可以指定节点或沿用官方分配；离线缓存的目录和音频格式也在这里设置。

![基础设置](assets/screenshots/settings.png)

「字幕与翻译」可以接入你自己的语音识别服务（如 Gemini），为没有字幕的视频自动生成字幕，并可选翻译成双语显示。

![字幕与翻译设置](assets/screenshots/settings-subtitles.png)

## 安装

从 [Releases](https://github.com/lttstore/BiliNative/releases/latest) 下载以下任一版本：

- **安装版** `BiliNativeApp-win-Setup.exe`：运行后直接安装并启动，无需管理员权限。应用安装在 `%LocalAppData%\BiliNativeApp`（即 `C:\Users\<用户名>\AppData\Local\BiliNativeApp`），并在开始菜单和桌面创建快捷方式。
- **便携版** `BiliNativeApp-win-Portable.zip`：解压到任意位置，运行其中的 `BiliNative.exe`。需要自定义安装位置时选择此版本。

两个版本都会在启动时检查新版本，发现后弹出更新窗口，确认下载后自动安装并重启；也可以在「设置 › 关于」中手动检查。便携版请放在当前用户有写入权限的目录（例如不要放进 `Program Files`），否则无法自动更新。

## 发布

每次推送到 `main` 都会由 CI 发布一个新版本。更新窗口显示的内容来自仓库根目录的 `RELEASE_NOTES.md`：`## 重要更新` 小节的条目默认展示，其余小节在展开后显示。发布前把这个文件改写为本次发布的改动，删掉上一版的条目；一次更新跨过多个版本时，更新窗口会按从新到旧合并期间每个版本的说明。

## 构建

需要 Windows 10 2004 或更高版本，以及 .NET 10 SDK。播放内核 libmpv 不随仓库提供，首次构建前先运行脚本下载：

```powershell
.\tools\fetch-libmpv.ps1
dotnet build src\BiliNative.App\BiliNative.App.csproj -c Release -p:Platform=x64
```

## 致谢

- [Bili CDN Switcher](https://github.com/liiliiliil/bili-cdn-switcher)（liiliiliil）：CDN 节点优选的候选节点、两阶段测速和切换策略参考了它的设计。
- [哔哩助理 Bili.Copilot](https://github.com/Richasy/Bili.Copilot)（Richasy）：开发初期参考了它的整体架构和基于 mpv 的播放实现。
- [bilibili-API-collect](https://github.com/SocialSisterYi/bilibili-API-collect)：接口参数与签名规则主要参考这个项目整理的文档。

## 素材与商标

应用中的图标、插画与动画均为本项目自行绘制，生成脚本见 `tools/`。分享面板的 QQ、QQ空间、微信、微博图标取自 [Simple Icons](https://simpleicons.org)（CC0 1.0）。「哔哩哔哩」「bilibili」以及上述各品牌名称和标志是其各自所有者的商标。

安装包内附带的播放内核 `libmpv-2.dll` 来自 [mpv](https://mpv.io)，由 [lttstore/mpv-winbuild](https://github.com/lttstore/mpv-winbuild) 构建：它在 [zhongfly/mpv-winbuild](https://github.com/zhongfly/mpv-winbuild) 的基础上固定了各组件的版本，并给 FFmpeg 的插帧滤镜打了一个补丁。`libmpv-2.dll` 按其自身的 GPL 协议分发，构建脚本、补丁和各组件的源码版本见上述项目。

## 许可

[MIT](LICENSE)
