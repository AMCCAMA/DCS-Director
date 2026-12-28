<p align="center"><img src="docs/media/director.svg" alt="DCS Director" width="100%"></p>

<p align="center"><strong>简体中文</strong>　 / 　<a href="docs/Home.en.md">English</a></p>

# DCS 导演控制台

为 DCS World 的两类工作而设计。**任务膝板**用来在起飞前检查航线、整理简报、生成座舱页面。**导演控制台**用来在开飞后观察编组、跟踪航迹，并与受邀成员协同。

**[图解安装](docs/Install.zh-CN.md)**　·　**[使用手册](docs/Guide.zh-CN.md)**　·　[任务膝板](#kneeboard)　·　[导演控制台](#director)　·　[从源码启动](#start)

> Windows x64　·　.NET 10　·　首次启动默认简体中文，可在右上角齿轮中切换 English。<br>
> 下方是程序在格鲁吉亚巴统附近的真实地形上绘制的演示画面。航线、编组和遥测均为模拟数据。点击静态图可查看原图。

<a id="kneeboard"></a>

## 01　任务膝板

**从一条航线，到座舱里可以翻阅的页面。** 拖入 `.miz` 或打开练习航线，选中自己的编组。左侧管理编组，右侧编辑航点，底部播放条可以定位到任意时刻。离线编辑无需开服。

![任务膝板动态演示，云雀 01 从巴统近郊起飞，沿海岸穿过山谷](docs/media/zh/route.gif)

*航线回放 · 看飞机沿 00–05 号航点移动。拖动时间轴可以检查过点时刻。回放按计划插值，不执行任务脚本。*

### 规划、核对、出图

| 想完成的事 | 在哪里操作 |
| --- | --- |
| 画一条航线 | 在 **航点编辑** 里加点或拖动编号，调整高度、速度、到达时间和备注。切换当地时间或祖鲁时间，对照预计飞行时长 |
| 看航线经过哪些山脊 | 在 **3D** 中用鼠标中键调整视角。切到 **剖面** 选两个端点，沿曲线移动指针回查地图位置 |
| 整理飞行简报 | 按成员检查挂载、油量、无线电预设，选择起降场、加油机和预警机。可用项目取决于机型与本地资料 |
| 保存和分发 | 用 `Ctrl+S` 留一份可编辑的 `.knee.json`，再按编组导出 PDF、PNG 压缩包，或把膝板写入任务副本 |

### 出图前，先看这两处

[![地形剖面，地图上的标记与下方曲线相互对应](docs/media/zh/profile.jpg)](docs/media/zh/profile.jpg)

**航段剖面**　A 到 B 约 12 公里。沿曲线找到最高处，再回到航点表核对计划高度与高度基准。

<p align="center"><a href="docs/media/zh/export.jpg"><img src="docs/media/zh/export.jpg" width="680" alt="生成膝板预览，右侧可切换页面、单位与导出范围"></a></p>

**膝板预览**　这里是云雀 01 的第 1 页。点 **下一页** 查看航路表，确认单位和导出编组。只需要座舱页面时，另存副本并选择 **仅写膝板**。

[学习编辑与回放 →](docs/Guide.zh-CN.md#kneeboard)　　[预览、批量导出与写入任务 →](docs/Guide.zh-CN.md#export)

<a id="director"></a>

## 02　导演控制台

**从全场态势，跟到单个编组。** 房主在开服电脑上安装主机插件，载入任务并解除暂停。在导演工作区连接对应实例，即可按玩家、编组、单位或型号查找目标。

![导演控制台动态演示，六个模拟编组沿巴统海岸飞行，实时更新位置和尾迹](docs/media/zh/trails.gif)

*编组尾迹 · 选中 Aster 01 后，右侧显示速度、高度与油量。彩色曲线记录最近的航迹，垂线连接空中位置和下方地表。*

### 观察、筛选、协作

| 你正在关注 | 控制台提供的操作 |
| --- | --- |
| 全场和单组 | 切换 2D 与 3D，按阵营或类型筛选。点选一个编组，查看成员、航路和主机传回的状态 |
| 飞行轨迹 | 在 **显示** 中打开飞行尾迹，选择保留 15 秒至 10 分钟，或仅跟踪选中编组 |
| 参考范围 | 分别设置红蓝方颜色和透明度。可查看地形遮挡，或切换到指定目标高度的贴地通视 |
| 现场调度 | 在权限与主机支持的范围内查看在线机组、预放置单位、编辑 AI 航路或发送消息 |
| 远程协作 | 房主开启共享并私下分发邀请。成员先以只读方式加入，由房主按需授予权限。结束后停止共享 |

[![控制台显示面板，勾选攻击范围后可调整类型、颜色、遮挡与透明度](docs/media/zh/display.jpg)](docs/media/zh/display.jpg)

**读懂参考圈**　右侧可以按阵营和种类减少重叠。2D 投影中某处上空可能仍然可见，低空情况要按目标高度单独查看。图中范围使用演示值，不能用来判断实际命中结果。

[主机插件与连接 →](docs/Install.zh-CN.md#host)　　[控制台手册 →](docs/Guide.zh-CN.md#live)　　[尾迹 →](docs/Guide.zh-CN.md#trails)　　[范围与遮挡 →](docs/Guide.zh-CN.md#ranges)　　[共享与权限 →](docs/Guide.zh-CN.md#sharing)

<a id="start"></a>

## 从源码启动

1. 在 **Code → Download ZIP** 下载源码，完整解压。安装 [.NET 10 SDK x64](https://dotnet.microsoft.com/download/dotnet/10.0)。
2. 在包含 `DCS Director.sln` 的目录打开 PowerShell，执行以下命令。

~~~powershell
dotnet build "DCS Director.sln" -c Release
& ".\bin\Release\net10.0-windows\DCS导演控制台.exe"
~~~

3. 选择含有 `Mods\terrains` 的游戏安装根目录，核对识别出的战区。先选练习航线，点 **适配** 验证地图显示。

详细步骤见[图解安装](docs/Install.zh-CN.md)。地图使用本机已安装的战区，远程加入也需要本地地图。缺少机型图库时使用分类符号。机场、离线挂载和参考范围取决于[本地资料](docs/Install.zh-CN.md#data)。默认使用 WPF 呈现，可选用 [Direct3D 11 渲染预览](docs/Install.zh-CN.md#preview)。

<details>
<summary><strong>查看工程目录</strong></summary>

| 目录 | 内容 |
| --- | --- |
| [src](src) | 应用与工作区、任务、膝板、导演、连接、地图、地形、范围和渲染 |
| [Bridge](Bridge) | DCS 主机插件与 Lua 接口 |
| [Shaders](Shaders) | Direct3D 着色器 |
| [Tools](Tools) | 版本管理和源码清单检查 |
| [docs](docs) | 中英文图解手册、快速上手和演示图片 |

</details>

---

演示地形由程序根据 [Mapzen Terrain Tiles](https://registry.opendata.aws/terrain-tiles/) 公开高程绘制。[数据来源与署名](docs/Guide.zh-CN.md#sources)。仓库不含玩家任务、游戏战区、原始高程瓦片或安装包。

DCS World 由 Eagle Dynamics 提供。DCS Director 是独立开发的模拟飞行工具。当前保留现有权利，未授予开源许可。
