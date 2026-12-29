<p align="center"><img src="docs/media/director.svg" alt="DCS Director" width="100%"></p>

<p align="center"><strong>简体中文</strong>　 / 　<a href="docs/Home.en.md">English</a></p>

<p align="center"><strong>为 DCS World 飞行员制作座舱膝板，让任务导演在地图上实时指挥。</strong></p>

<p align="center"><a href="https://github.com/AMCCAMA/DCS-Director/releases/latest"><strong>下载 Windows 版</strong></a>　 · 　<a href="docs/Install.zh-CN.md">安装手册</a>　 · 　<a href="docs/Guide.zh-CN.md">使用手册</a></p>

<a id="kneeboard"></a>

## 任务膝板

**对照单位攻击范围规划航线。** 导入 DCS 任务后，有[射程资料](docs/Install.zh-CN.md#data)的单位可在地图上显示参考攻击范围和地形遮挡。在三维地形上[回放航线](docs/media/zh/route.gif)，查看哪些航段进入覆盖区，再调整航点、高度和速度。

<p align="center"><a href="docs/media/zh/range.gif"><img src="docs/media/zh/range.gif" width="100%" alt="开启攻击范围和地形遮挡，对照航点回放航线"></a></p>

**调整武器挂载。** 有[机型挂点资料](docs/Install.zh-CN.md#data)时，可逐个挂点选择武器、吊舱或副油箱，同时核对已用挂点和外挂总重。

<p align="center"><a href="docs/media/zh/loadout.gif"><img src="docs/media/zh/loadout.gif" width="620" alt="示例教练机逐站选择训练弹、副油箱和吊舱，核对总重并应用挂载"></a></p>

**编辑无线电预设。** 修改频道频率、调制方式和名称，为塔台、编组和地面联络分别设置频道。同一套预设可以应用到组内同型机。

<p align="center"><a href="docs/media/zh/radio.gif"><img src="docs/media/zh/radio.gif" width="620" alt="修改编组频率，新增地面联络频道并保存"></a></p>

**把膝板带进座舱。** 按编组将膝板写入任务副本。在 DCS World 中打开膝板，对照航线图和航路表检查航点，翻页核对各挂点的武器，再查找无线电频道。还可加入起降场和支援机资料，或导出 PDF 和 PNG。攻击范围仅在规划地图上显示。

<p align="center"><a href="docs/media/zh/export.webp"><img src="docs/media/zh/export.webp" width="100%" alt="将 Aster 01 膝板写入任务副本，在 DCS 的 Su-25T 座舱内打开膝板，依次查看航线图、航路表、挂载和无线电频道"></a></p>

<a id="director"></a>

## 导演控制台

先看导演如何在地图上发出指令，再看巴统机场的 DCS World 实拍。游戏画面来自独立的演示任务。

**实时放置单位。** 任务进行中，导演可以直接在地图上放置固定翼飞机、直升机和地面单位，也可以提前为多个 AI 编组设定位置、航向和航路，在需要时让增援入场。

<p align="center"><a href="docs/media/zh/deploy.webp"><img src="docs/media/zh/deploy.webp" width="100%" alt="在控制台预放两架 UH-1H，随后切到 DCS 实拍，双机飞抵巴统机场，近景跟拍其中一架"></a></p>

**投放烟雾，标记现场。** 在地图上选定位置，用白色、绿色或红色烟雾标记集结点或着陆区。使用定时烟柱时，还能指定大小和持续时间。

<p align="center"><a href="docs/media/zh/smoke.webp"><img src="docs/media/zh/smoke.webp" width="100%" alt="在控制台选择绿色烟雾，随后切到 DCS 实拍，绿烟在跑道旁升起"></a></p>

**实时发送消息给指定编组。** 在地图上点选收件编组，单独发送任务指令或航线变更通知。消息可附带地点坐标或单位的最新坐标与海拔，并可设置在机组屏幕上的显示时长。

<p align="center"><a href="docs/media/zh/message.webp"><img src="docs/media/zh/message.webp" width="100%" alt="向 Aster 01 发送集合指令，随后切到 DCS 座舱实拍，放大查看机组收到的消息和坐标"></a></p>

**跟踪态势，协同指挥。** 在二维和三维地图上跟踪飞行尾迹，查看速度、高度和剩余油量。受邀成员可远程查看同一场任务，按房主授予的权限分工协作。

<p align="center"><a href="docs/media/zh/trails.gif"><img src="docs/media/zh/trails.gif" width="49%" alt="跟踪编组与飞行尾迹"></a> <a href="docs/media/zh/display.jpg"><img src="docs/media/zh/display.jpg" width="49%" alt="查看单位筛选、攻击范围和地形"></a></p>

---

DCS Director 源代码采用 [GNU AGPL v3.0](LICENSE)（仅第 3 版）授权。第三方组件沿用[各自的许可证](docs/THIRD-PARTY-NOTICES.txt)。
