[Home](Home.en.md) / **Installation** / [User guide](Guide.en.md) · [简体中文](Install.zh-CN.md)

# Install and launch

| Workflow | Requirements | Host bridge |
| --- | --- | --- |
| Edit missions and export kneeboards | Windows x64, .NET 10 SDK, a local DCS theater | Not required |
| Host a multiplayer mission | The same setup and a DCS host profile initialized at least once | Install on the hosting PC for that profile |
| Join a remote session | Desktop app, local DCS theater and a host invitation | Only the host installs it |

## 1. Get the source

On the repository page, choose **Code → Download ZIP** and extract the entire archive to a writable directory. Alternatively, clone the repository with Git. Open the folder containing `DCS Director.sln` in File Explorer, then select **Open in Terminal**.

The repository download contains source code. Build it before launching the program.

## 2. Build and run

Install the [Windows x64 .NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and reopen PowerShell. The first command should list a `10.0.x` SDK. Restoring packages requires access to NuGet or an existing local cache.

~~~powershell
dotnet --list-sdks
dotnet restore "DCS Director.csproj"
dotnet build "DCS Director.sln" -c Release --no-restore
& ".\bin\Release\net10.0-windows\DCS导演控制台.exe"
~~~

You can now launch the EXE directly. Keep the DLLs, JSON files and `Bridge` folder beside it. To use this build on another PC, copy the complete output folder and install the x64 **.NET 10 Desktop Runtime** on that PC.

## 3. Switch to English and select the right folders

The first dialog is in Simplified Chinese. Choose the installation containing `Mods\terrains` and click **确认并继续** to confirm, or **稍后设置** to skip. Click the gear at the upper right of the main window and select **English**. The app remembers your choice.

![Game root for terrain and Saved Games profile for the host plugin](media/en/setup.svg)

**Figure 1 · Find the right level.** For maps, select the folder that contains `Mods`. Only the computer hosting a session needs a profile. Its `Config` folder should belong to the instance you run.

| Setting | Select | Verify |
| --- | --- | --- |
| DCS installation | The client or dedicated server installation root | It contains `Mods\terrains` and the theater list appears |
| Settings → Folders & host plugin → host profile | The hosting instance under Saved Games | It contains `Config` and belongs to the instance running the mission |

![DCS folder picker with two installed theaters](media/en/folder.png)

**Figure 2 · Check the green status line.** Click **Browse** (选择文件夹). Here the app found Caucasus and Marianas. Your list depends on what you installed. If it is empty, check that you picked the game root one level above `Mods`.

If the map shows gray hatching, check the installed theater first. Remote sharing does not transfer terrain.

**Quick check**　Select a practice flight, click **Fit**, switch between 2D and 3D, then click **Export** to open the page preview. For offline kneeboards, continue to the [user guide](Guide.en.md).

![Kneeboard workspace with group list, numbered route and waypoint editor](media/en/kneeboard.jpg)

**Figure 3 · Test the workspace.** Select a group on the left. You should see numbered waypoints in the center and an editor on the right. The [Batumi example](Guide.en.md#sources) uses a custom route and dusk lighting. The built-in practice flight will look different.

<a id="host"></a>

## 4. Connect a local host

1. Run the intended DCS instance once to create its profile. Close DCS and the dedicated server before installing or updating the bridge.
2. In **Settings → Folders & host plugin**, choose the client or dedicated server. Typical profiles are `%USERPROFILE%\Saved Games\DCS` and `%USERPROFILE%\Saved Games\DCS.dcs_serverrelease`. Select your actual profile if customized.
3. Install or check the host plugin for each instance individually. If an unknown modification is reported, keep the original files and have the host review them.
4. Start the host, load a mission and unpause. Switch to **Director**, verify the instance and connect. The current mission title and live groups confirm that snapshots are arriving.

The files are `Scripts\Hooks\SkyDirectorHook.lua`, `Scripts\SkyDirector\Mission.lua` and `Scripts\SkyDirector\Catalog.lua` under the selected profile. Remote guests can skip this section.

<a id="data"></a>

## 5. Optional local data

You can build without any external data pack. Features depend on the data available on your machine.

| Missing data | Expected behavior |
| --- | --- |
| Offline terrain or city indexes | Local DCS theaters supply the map. Uncovered areas retain the no-data pattern |
| Airfield or runway tables | The corresponding airfield list is unavailable |
| Model artwork | Five generic symbols distinguish aircraft, helicopters, ships, ground units and statics |
| Aircraft loadout and radio catalog | Original mission values are retained. Offline reconfiguration requires the relevant station definitions |
| Reference ranges | Available host values are used. Units without known values have no estimated ring |

<a id="preview"></a>

## 6. Optional Direct3D 11 preview

Close the normal app and run the following command from the source folder. Use a new output directory. The preview keeps host profiles separate and uses temporary graphics settings.

~~~powershell
& ".\bin\Release\net10.0-windows\DCS导演控制台.exe" --map-preview ".\artifacts\preview" --gpu --d3d11-map --english
~~~

Close the preview and launch normally to return to WPF presentation. The normal GPU computation setting is independent of this preview.

## Updates and troubleshooting

- **SDK missing**　Install the x64 SDK, reopen the terminal and run `dotnet --list-sdks` again.
- **Build cannot replace a file**　Save your project and close the running app before rebuilding.
- **Multiple DCS instances**　The game folder supplies terrain. The Saved Games profile selects the host. Disable auto-detection and choose the instance manually if necessary.
- **Update**　Save, close, update the source and rebuild. For a host, stop DCS before reinstalling or checking the bridge.
- **Remove**　Stop sharing and close the app. Keep your mission and project files before removing the build directory. Host scripts and local settings are separate. Check the profile and back it up before changing those files.
