[Home](Home.en.md) / **Installation** / [User guide](Guide.en.md) · [简体中文](Install.zh-CN.md)

# Install and launch

Open **Assets** on the [latest release](https://github.com/AMCCAMA/DCS-Director/releases/latest). Choose either Windows 10/11 x64 package. Both include the desktop runtime.

| Edition | File ending | Launch from |
| --- | --- | --- |
| [EXE installer](#setup) | `-Setup-x64.exe` | Start menu or desktop shortcut |
| [Portable ZIP](#portable) | `-win-x64.zip` | `DCS Director.exe` in the extracted folder |

<a id="setup"></a>

## 1. EXE installer

1. Run the installer and select **下一步** (Next).
2. Under **安装位置** (Location), keep the default folder or choose a folder for the current Windows user.
3. Under **快捷方式** (Shortcuts), choose whether to add a desktop shortcut. Check the destination and click **安装** (Install).
4. Leave **启动 DCS Director** (Launch) checked and click **完成** (Finish). Continue to [first launch](#first).

<a id="portable"></a>

## 2. Portable ZIP

1. Right-click the file ending in `-win-x64.zip`, select **Extract All** and choose a new writable folder.
2. Open the extracted folder. Find **DCS Director.exe** alongside the `Assets`, `Bridge` and `docs` folders and the DLL files.
3. Double-click the executable. Keep all files together when moving the app. Running inside the archive or moving only the EXE can leave required files behind.

<a id="first"></a>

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

Check that the required DCS theater is installed on each computer, including remote viewers.

| Missing data | Expected behavior |
| --- | --- |
| Offline terrain or city indexes | Local DCS theaters supply the map. Uncovered areas retain the no-data pattern |
| Airfield or runway tables | The corresponding airfield list is unavailable |
| Model artwork | Five generic symbols distinguish aircraft, helicopters, ships, ground units and statics |
| Aircraft loadout and radio catalog | Original mission values are retained. Offline reconfiguration requires the relevant station definitions |
| Reference ranges | Available host values are used. Units without known values have no estimated ring |

## Update or remove

- **Installer**　Save projects, exit the app and run the new installer. If the installation uses the original Chinese folder name, the installer renames that folder to DCS Director and keeps your files inside it. To uninstall, find DCS Director under Apps in Windows Settings.
- **Portable**　Extract the new version into a fresh folder. Confirm you can open your projects and move personal files out before removing the old folder.
- **Host plugin**　Only the host needs this step. Stop DCS and check the correct profile under **Folders & host plugin** after an update. Host scripts and personal settings live outside the app folder.
