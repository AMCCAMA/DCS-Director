<p align="center"><img src="docs/flight-deck.svg" alt="DCS Director · 任务膝板与导演控制台" width="100%"></p>

<p align="center"><strong>简体中文</strong>　│　<a href="README.en.md">English</a></p>

# DCS 导演控制台

在起飞前整理航线、生成座舱膝板。任务开始后，切到导演控制台，在同一张地图上跟踪编组、航迹和在线机组。

**[安装与首次启动](docs/Install.zh-CN.md)**　·　**[使用手册](使用说明.md)**　·　**[主机连接](docs/Install.zh-CN.md#host)**　·　**[English guide](docs/Guide.en.md)**

> **Windows x64　·　.NET 10　·　简体中文 / English**<br>
> 当前提供源码。首次启动默认简体中文，点右上角齿轮即可切换语言。地图从使用者自己的 DCS World 安装目录读取战区数据。

## 从一次飞行开始

| 你想做什么 | 从哪里开始 | 完成后 |
| --- | --- | --- |
| 先试一下地图 | 启动后选择练习航线，点 **适配** | 在 2D 核对距离，在 3D 旋转视角、查看地形剖面 |
| 做一份膝板 | 拖入 `.miz`，选择编组，填写航点和飞行简报 | 预览并导出 PDF、PNG 压缩包，或写入任务副本 |
| 组织多人飞行 | 在开服电脑安装主机插件，载入任务并解除暂停 | 在 **导演控制台** 查看在线机组、航迹和单位状态 |
| 请队友协助 | 房主开启 **远程共享**，私发地址和邀请码 | 成员先以只读方式加入，由房主决定是否授予操作权限 |

## 从源码启动

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在解压后的项目根目录打开 PowerShell。

~~~powershell
dotnet build "DCS Director.sln" -c Release
& ".\bin\Release\net10.0-windows\DCS导演控制台.exe"
~~~

第一次打开时，选择含有 `Mods\terrains` 的游戏安装目录。只编辑膝板时无需开服，也无需安装主机插件。

## 三个常用操作

- **留一份可编辑工程**　用 `Ctrl+S` 保存 `.knee.json`。需要把更改带进游戏时，再在导出窗口另存一份 `.miz`。
- **看清山谷**　切到 3D，按住鼠标中键拖动。比较高度时，把高程倍率调回 1×。灰色斜纹表示缺少地形数据。
- **把画面分享给队友**　接收者可以看到双方态势和玩家昵称。只向受信任的成员分享邀请码，并在任务结束后停止共享。

## 源码版包含什么

仓库包含 WPF 桌面程序、Direct3D 11 渲染代码、着色器和 DCS 主机插件。默认使用 WPF 呈现，另有[独立渲染预览](docs/Install.zh-CN.md#preview)。没有本地机型图库时，单位使用分类符号。机场、离线挂载和参考射程等功能取决于本机可用资料，详见[功能边界](docs/Install.zh-CN.md#data)。

仓库不附带游戏文件、战区地图、玩家任务或安装包。DCS World 由 Eagle Dynamics 提供。本项目为独立开发的模拟飞行工具，当前未授予开源许可。
