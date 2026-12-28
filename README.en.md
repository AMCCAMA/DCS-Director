<p align="center"><img src="docs/flight-deck.svg" alt="DCS Director · Kneeboard and live control" width="100%"></p>

<p align="center"><a href="README.md">简体中文</a>　│　<strong>English</strong></p>

# DCS Director

Plan a route and build a cockpit kneeboard before takeoff. Once the mission starts, switch to Director to follow groups, flight trails and online crews on the same map.

**[Installation](docs/Install.en.md)** · **[User guide](docs/Guide.en.md)** · **[Host setup](docs/Install.en.md#host)** · **[中文手册](使用说明.md)**

> **Windows x64 · .NET 10 · 简体中文 / English**<br>
> This repository provides source code. On first launch, choose your DCS installation or select **稍后设置** to defer. Click the gear at the top right and select **English**. Your choice is saved.

## Choose a workflow

| Goal | Start here | Result |
| --- | --- | --- |
| Explore the map | Select a practice flight and click **Fit** | Measure distances in 2D or inspect terrain profiles in 3D |
| Make a kneeboard | Drop a `.miz` file, pick a group and edit waypoints and briefing notes | Export PDF, a PNG archive or a separate mission copy |
| Run a session | Install the bridge on the hosting PC, load a mission and unpause | See crew names, unit status and flight trails in **Director** |
| Invite another director | Start **Share** and send the address and code privately | Guests join as viewers. The host grants control separately |

## Run from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Open PowerShell in the folder that contains the solution.

~~~powershell
dotnet build "DCS Director.sln" -c Release
& ".\bin\Release\net10.0-windows\DCS导演控制台.exe"
~~~

Select the DCS installation containing `Mods\terrains`. You can prepare kneeboards without running a server or installing the bridge.

## Three things worth knowing

- **Save an editable project.** `Ctrl+S` saves a `.knee.json` file. Use the export window to write changes to a new `.miz` when you want to fly it.
- **Check a valley.** Switch to 3D and drag with the middle mouse button. Set elevation to 1× when comparing heights. Gray hatching marks missing terrain data.
- **Share with care.** Guests can see both sides and player names. Invite trusted members only and stop sharing after the session.

## What is included

The repository contains the WPF application, Direct3D 11 rendering code, shaders and the DCS host bridge. WPF is the default presentation path. An [independent renderer preview](docs/Install.en.md#preview) is also available. The application uses category symbols when local artwork is absent. See [optional data](docs/Install.en.md#data) for limits on airfields, offline loadouts and reference ranges.

Game files, theater maps, player missions and installers are not included. DCS World is a product of Eagle Dynamics. This independent flight simulation project currently has no open-source license.
