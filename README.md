# BiliNative

BiliNative 是一个用 WinUI 3 和 .NET 编写的哔哩哔哩 Windows 原生客户端，提供首页推荐、精选、动态、搜索、个人空间、视频播放（含弹幕与字幕）和离线缓存。

本项目是非官方的第三方客户端，与哔哩哔哩（上海宽娱数码科技有限公司）没有任何关联，也未获其认可。

## 安装

从 [Releases](https://github.com/lttstore/BiliNative/releases/latest) 下载以下任一版本：

- **安装版** `BiliNativeApp-win-Setup.exe`：运行后直接安装并启动，无需管理员权限。应用安装在 `%LocalAppData%\BiliNativeApp`（即 `C:\Users\<用户名>\AppData\Local\BiliNativeApp`），并在开始菜单和桌面创建快捷方式。
- **便携版** `BiliNativeApp-win-Portable.zip`：解压到任意位置，运行其中的 `BiliNative.exe`。需要自定义安装位置时选择此版本。

两个版本都会在启动时检查新版本，发现后弹出更新窗口，确认下载后自动安装并重启；也可以在「设置 › 关于」中手动检查。便携版请放在当前用户有写入权限的目录（例如不要放进 `Program Files`），否则无法自动更新。

## 发布

每次推送到 `main` 都会由 CI 发布一个新版本。更新窗口显示的内容来自仓库根目录的 `RELEASE_NOTES.md`：`## 重要更新` 小节的条目默认展示，其余小节在展开后显示。发布前按本次改动更新这个文件。

## 构建

需要 Windows 10 2004 或更高版本，以及 .NET 10 SDK。播放内核 libmpv 不随仓库提供，首次构建前先运行脚本下载：

```powershell
.\tools\fetch-libmpv.ps1
dotnet build src\BiliNative.App\BiliNative.App.csproj -c Release -p:Platform=x64
```

## 素材与商标

应用中的图标、插画与动画均为本项目自行绘制，生成脚本见 `tools/`。分享面板的 QQ、QQ空间、微信、微博图标取自 [Simple Icons](https://simpleicons.org)（CC0 1.0）。「哔哩哔哩」「bilibili」以及上述各品牌名称和标志是其各自所有者的商标。

安装包内附带的播放内核 `libmpv-2.dll` 来自 [mpv](https://mpv.io)（构建取自 [zhongfly/mpv-winbuild](https://github.com/zhongfly/mpv-winbuild)），按其自身的 GPL 协议分发，源码见上述项目。

## 许可

[MIT](LICENSE)
