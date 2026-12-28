<p align="center"><img src="media/director.svg" alt="DCS Director" width="100%"></p>

<p align="center"><a href="../README.md">简体中文</a>　 / 　<strong>English</strong></p>

# DCS Director

Two workspaces for DCS World. Use **Kneeboard** before a flight to check a route, prepare a briefing and make cockpit pages. Open **Director** during a session to follow groups and work with invited teammates.

**[Illustrated installation](Install.en.md)** · **[User guide](Guide.en.md)** · [Kneeboard](#kneeboard) · [Director](#director) · [Build from source](#start)

> Windows x64 · .NET 10 · The first launch uses Simplified Chinese. Click the gear at the upper right and choose **English**.<br>
> The app renders real terrain around Batumi, Georgia. Flights, groups and telemetry are simulated. Select a still image for the full view.

<a id="kneeboard"></a>

## 01　Kneeboard

**Turn a route into cockpit pages.** Drop a `.miz` file into the app or open a practice flight. Select a group on the left, edit waypoints on the right and scrub through the flight on the bottom timeline. You can prepare a kneeboard offline.

![Kneeboard animation showing Lark 01 flying along the coast and inland above a valley](media/en/route.gif)

*Route replay · Follow the aircraft from 00 to 05. Compare the clock with planned arrivals. Replay interpolates the route and skips mission scripts.*

### Plan, review and export

| Goal | How to get there |
| --- | --- |
| Build a route | Add or drag numbered waypoints. Edit altitude, speed, arrival and notes. Switch between local and Zulu time to check the schedule |
| Check a ridge | Rotate the **3D** view with the middle mouse button. Select two points with **Profile** and move along the curve to locate terrain on the map |
| Prepare the briefing | Review each member’s stores, fuel and radios. Assign departure and arrival fields, tankers and early warning flights where local data permits |
| Keep a working copy | Save a `.knee.json` with `Ctrl+S`. Export a PDF or a PNG ZIP per group, or write the pages to a mission copy |

### Two checks before export

[![Terrain profile showing the same sample point on the map and graph](media/en/profile.jpg)](media/en/profile.jpg)

**Terrain profile**　A to B spans about 12 km. Find the ridge on the graph, then verify the planned altitude and its reference in the waypoint table.

<p align="center"><a href="media/en/export.jpg"><img src="media/en/export.jpg" width="680" alt="Kneeboard preview with page, unit and group selection"></a></p>

**Page preview**　This is the first page for Lark 01. Click **Next** to check the route table. Confirm units and selected groups. If you only need cockpit pages, write them into a copy and leave the synchronization options off.

[Edit and replay a route →](Guide.en.md#route)　　[Preview, export and write to a mission →](Guide.en.md#export)

<a id="director"></a>

## 02　Director

**Follow the whole session or one group.** Install the host plugin on the computer running the session. Load a mission, unpause it and connect to the matching profile in Director. Search by player, group, unit or model.

![Director animation showing six simulated groups and moving trails on the Black Sea coast](media/en/trails.gif)

*Flight trails · Select Aster 01 to follow speed, altitude and fuel on the right. The curves trace recent movement. Vertical lines connect airborne positions to the ground.*

### Observe, filter and collaborate

| Focus | Controls |
| --- | --- |
| Whole session or single flight | Switch between 2D and 3D. Filter by coalition or category, then select a group to inspect members, routes and host updates |
| Recent paths | Enable trails under **Display**. Keep 15 seconds to 10 minutes of history or isolate the selected group |
| Range estimates | Adjust coalition colors and opacity. Inspect terrain masking or switch to line of sight at a specific height above ground |
| Session management | Review crew, stage units, edit AI routes and send messages as allowed by host capabilities and permissions |
| Remote collaboration | Share the invitation privately. Guests join read-only. The host can grant access as needed and stop sharing when the session ends |

[![Director display panel with coalition filters, reference range and opacity](media/en/display.jpg)](media/en/display.jpg)

**Read a range overlay**　Filter by coalition and category to reduce overlap. A point inside the 2D projection can have visibility only at higher altitudes. Check ground-relative visibility separately. The illustrated range uses a sample value and cannot predict a hit.

[Connect a host →](Install.en.md#host)　　[Live session →](Guide.en.md#live)　　[Trails →](Guide.en.md#trails)　　[Range and masking →](Guide.en.md#ranges)　　[Sharing and permissions →](Guide.en.md#sharing)

<a id="start"></a>

## Build from source

1. Choose **Code → Download ZIP** and extract the entire folder. Install the [Windows x64 .NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Open PowerShell in the folder containing `DCS Director.sln` and run these commands.

~~~powershell
dotnet build "DCS Director.sln" -c Release
& ".\bin\Release\net10.0-windows\DCS导演控制台.exe"
~~~

3. Choose the DCS installation containing `Mods\terrains`. Check the theater list and click **确认并继续**. Switch to English in Settings. Select a practice flight and click **Fit**.

See the [illustrated installation guide](Install.en.md) for details. Remote guests also need local terrain. Generic symbols appear when aircraft art is unavailable. Airfields, offline loadouts and reference ranges depend on [local data](Install.en.md#data). WPF is the default presentation path. A [Direct3D 11 preview](Install.en.md#preview) is available.

<details>
<summary><strong>Source layout</strong></summary>

| Folder | Contents |
| --- | --- |
| [src](../src) | Application, workspace, missions, kneeboard, director, connections, map, terrain, ranges and rendering |
| [Bridge](../Bridge) | DCS host plugin and Lua interfaces |
| [Shaders](../Shaders) | Direct3D shaders |
| [Tools](../Tools) | Version and source checks |
| [docs](./) | Illustrated guides, quick start and demonstration media |

</details>

---

Terrain in the examples is rendered from [Mapzen Terrain Tiles](https://registry.opendata.aws/terrain-tiles/). See [data credits](Guide.en.md#sources). The repository excludes player missions, game terrain, raw elevation tiles and application installers.

DCS World is provided by Eagle Dynamics. DCS Director is an independent simulation tool. All rights reserved. No open-source license has been granted.
