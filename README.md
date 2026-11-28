# BiliNative

BiliNative 是一个用 WinUI 3 和 .NET 编写的哔哩哔哩 Windows 原生客户端，提供首页推荐、精选、动态、搜索、个人空间、视频播放（含弹幕与字幕）和离线缓存。

本项目是非官方的第三方客户端，与哔哩哔哩（上海宽娱数码科技有限公司）没有任何关联，也未获其认可。

## 安装

从 [Releases](https://github.com/lttstore/BiliNative/releases/latest) 下载 `BiliNativeApp-win-Setup.exe` 运行即可。应用启动时会在后台下载新版本，下次启动时自动完成更新；也可以在「设置 › 关于」中手动检查。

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
