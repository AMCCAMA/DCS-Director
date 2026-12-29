[Home](Home.en.md) / [Install](Install.en.md) / **User guide** · [简体中文](Guide.zh-CN.md)

# DCS Director user guide

Click the gear at the top right and choose **English** or **简体中文**. The first launch defaults to Simplified Chinese. Mission names, callsigns, notes and messages keep their original text.

[First flight](#first) · [Map](#map) · [Flight plan](#route) · [Export](#export) · [Director](#live) · [Sharing](#sharing) · [Range display](#ranges) · [Troubleshooting](#help)

<a id="first"></a>

## 1. Make your first kneeboard

1. Complete [installation and folder selection](Install.en.md). Select **Kneeboard** from the workspace menu at the upper left. You can practice with the built-in routes without opening a mission.
2. Click **Open mission** or drag a local `.miz` into the window. Let terrain preloading finish. Press `Esc` to enter early if you want to continue while details load.
3. Select a flight group in the list and click **Fit**. Check its departure, route and arrival on the map.
4. In **Waypoints**, select a point, edit its label or notes, and click **Apply waypoint**. Review the group in **Briefing**.
5. Press `Ctrl+S` to save an editable `.knee.json` project. Click **Export**, check the selected groups, preview each page and choose **Export PDF**.
6. Open the PDF and check the group header, route, scale, units and waypoint order. To use the pages in the cockpit, follow [Write to a mission](#export).

![Kneeboard showing Lark 01 and the selected waypoint 02 on the coast](media/en/kneeboard.jpg)

**Figure 1 · Find a waypoint.** Choose the group on the left, then select **02 Coast** on the right. The number on the map highlights the same point. Click **Apply waypoint** and check the updated altitude and time in the list. These examples use [a fictional route over real terrain](#sources). Try the steps with your own flight.

| File | Purpose |
| --- | --- |
| `.miz` | DCS mission. Keep an untouched original for comparison |
| `.knee.json` | Editable project. Save this file to continue work later |
| PDF or PNG ZIP | Pages for review, printing or separate use |
| Exported `.miz` | Mission copy with kneeboard pages and the data changes you explicitly selected |

<a id="map"></a>

## 2. Navigate the map

| Action | Control |
| --- | --- |
| Move the view | Select **Pan** and drag. Use the wheel to zoom |
| Inspect relief | Switch to **3D**, hold the middle mouse button and drag to change heading and pitch |
| Return to the route | Click **Fit**. Switch to **2D** for a north-up view |
| Measure | Choose **Measure** and pick two points or units. Hold `Shift` to select the ground. Press `Esc` to exit |
| Adjust visual clutter | Open **Display** to toggle labels, buildings, roads, unit categories and other layers |

**Relief and scale.** Set the height multiplier to 1× for an unexaggerated view. Use the light menu to compare terrain at different times of day. The rendering preset does not change mission time or waypoint altitude.

**Terrain coverage.** An overview can appear before the final detailed layer. Gray hatching indicates unavailable data. If the expected land is missing, check the installed theater and game folder. Remote guests need their own local theater files.

**Graphics.** Start at medium quality. If movement is uneven, try a lower 3D grade or change the GPU in Settings. On unsupported hardware the app can use the CPU.

<a id="route"></a>

## 3. Plan a flight

![Planned route replay above the Batumi coast with aircraft and timeline](media/en/route.gif)

**Figure 2 · Check the timing.** Click **Replay** or drag the slider. Compare the clock as the aircraft passes each numbered point with the planned arrival in the list. Replay interpolates the flight plan and skips mission scripts and flight physics.

### Waypoints and timing

- Select the group first. The map and route list start numbering at **00**.
- Click **Add** to place successive points and press `Esc` to finish. Use **Drag** to move a numbered point. Release to apply the change or press `Esc` during the drag to cancel.
- Review altitude reference, speed and units before editing. Local time uses **L** and Zulu time uses **Z**. Check the UTC offset when moving between theaters.
- Enter times as `HH:MM:SS`. An arrival earlier than the previous point rolls into the following day. You can also type `00:12:00+1`. Leave arrival blank to estimate it from speed.
- Use `Ctrl+Z` and `Ctrl+Y` to undo and redo edits. Choose **Lock current extent** to keep a specific map crop. Content outside the 2D frame will be clipped on the page.

### Briefing and aircraft

Select a member in **Briefing**. Review fuel, countermeasures, stores, radio presets and support assignments. Confirm whether a change applies to one member or the whole group. Models with no matching local station catalog retain their original loadout.

Link a tanker or an airborne early warning flight from the map when present. Solid lines identify the selected flight. Dashed lines indicate the support route. Orbit anchors identify planned locations, not guaranteed future aircraft positions. Verify callsigns, frequencies and TACAN separately.

Choose departure and arrival airfields or carriers. If both use the same site, only one site page is needed. Airfield details depend on the installed theater and locally available reference tables.

<a id="export"></a>

## 4. Export and write to a mission

![Kneeboard preview showing the map page, group, units and export options](media/en/export.jpg)

**Figure 3 · Check the pages.** Select the group at the top right and click **Next** to check the table after the route map. Here the preview shows page 1 of 2. Check **Export groups** separately. You may have selected more groups than the one in the preview.

1. Select **Export → Export groups**. Choose individual groups or **All players**. Check the page headers for every group.
2. Review routes, notes, radio data, maps and support pages. The attack range overlay appears only in the desktop map.
3. Choose PDF, PNG ZIP or **Write to .miz**. For a first run, write to a new mission file. If combining multiple player groups in one mission, clear the option to create a separate mission per group.
4. The default mission write adds kneeboard pages. Select aircraft loadouts, radio presets, waypoints or support communications only when you intend to synchronize them.
5. Reopen the exported copy for inspection. If DCS or another editor changed the source in the meantime, reimport it before synchronizing. When updating an original, keep the backup and save the project again.
6. Check the result in the aircraft you plan to fly. Groups using the same module can share kneeboard pages in DCS. Use the page header to identify the flight.

### Open the kneeboard in the DCS cockpit

In **Write mission**, choose **Kneeboard only** and save a new `.miz` file. Load that copy in DCS World and enter the matching aircraft.

With the default Su-25T bindings, press `Right Shift + K` to open or close the kneeboard. Press `]` for the next page and `[` for the previous page. If DCS shows its own map first, turn the pages until you see your group name in the header.

The **Aster 01** flight in this recording has four pages. Check the route map and waypoint table, then review all 11 stations and the eight radio channels.

<p align="center"><a href="media/en/export.webp"><img src="media/en/export.webp" width="100%" alt="Write the Aster 01 kneeboard to a mission copy, then open it in the DCS Su-25T cockpit and flip through the route, waypoints, loadout and radio presets"></a></p>

<a id="live"></a>

## 5. Run a live session

Follow [host setup](Install.en.md#host) on the computer running the DCS host. Start a mission and unpause. Open **Director**, check the host profile and press **Connect**. If several hosts are active, choose the correct one. Disable **Auto-detect local host** to select a profile manually.

### Read the live picture

![Director with a selected group, aircraft trails and live data on the right](media/en/director.jpg)

**Figure 4 · Inspect a group.** Pick a group on the left, find its label on the map and read speed, altitude and fuel on the right. The six groups shown here are simulated. For your own session, check the connection status, mission name and clock.

- Search by player, group, unit or model. Check coalition and category filters before assuming a unit is absent.
- Select a group to inspect its members and route. Fit the route to the screen to review the full sequence. A group can have multiple occupied crew seats.
- **Display → Statics** controls objects placed in the mission. The building layer controls city scenery. They are independent.
- **Trails** keeps recent flight paths for a selected duration, from 15 seconds to 10 minutes. Restrict the view to the selected group to inspect one track.
- Live weapon symbols depend on data received from the host. An accepted command or a disappearing symbol does not confirm the outcome of an event.

<a id="trails"></a>

![Recent trails of six simulated groups along the Black Sea coast](media/en/trails.gif)

**Figure 5 · Follow movement.** Enable **Trails** under **Display**. Compare the full picture with the selected group alone. In 3D the vertical lines connect positions in the air to the ground below.

### Make changes deliberately

Use a training session and obtain host approval before modifying a live mission. **Stage** lets you check a proposed group before confirming placement. Verify the country, side, model, altitude and route. A staged group has not yet been created in the simulation.

In the selected group panel, inspect member details and the current route before submitting a command. Confirm the active group and review the host response. In the command panel, verify recipients and message duration before sending messages. Timed effects and active designations can persist in the simulation. Stop ongoing actions from the host controls. Destructive actions can immediately affect nearby players.

<a id="sharing"></a>

## 6. Share and join

**Host**

1. Connect to the local mission, then select **Share**. Choose a specific LAN or VPN adapter to limit the listening interface. Automatic selection listens on all local IPv4 adapters.
2. Check the address and port offered to guests. The default console port is TCP 42788, independent of the game port. The address suggested by DCS may differ from the one guests need.
3. Start sharing. Send the connection address and invitation code privately in separate messages. A one-time code is consumed after successful login. A reusable code remains valid for that host profile until revoked or otherwise invalidated.
4. Everyone starts as a viewer. Check each name and grant control only when needed. To remove a guest, invalidate any reusable invitation they can use and disconnect the session. Revoking a code alone does not remove a connected guest.
5. Closing the management panel leaves sharing active. Choose **Stop sharing** when finished. Changing missions or ending the host connection also ends sharing.

**Guest**

Use the same version of DCS Director. In **Director**, while disconnected, click **Join remote**. Paste the address into the host IP field, check the port, enter a nickname and the invitation code, then connect. You do not need the host plugin. Use a new one-time code to reconnect if the previous one was consumed.

> Guests can see both coalitions and player names. Treat connection details, codes and live screenshots as private. The app does not change firewall, router or VPN settings.

<a id="ranges"></a>

## 7. Interpret range overlays

![Display panel and an orange reference range on the map](media/en/display.jpg)

**Figure 6 · Isolate one layer.** Open **Display → Attack range**, choose a coalition and lower opacity to see the ground below. The orange overlay uses an example value. These estimates do not predict a hit and are omitted from exported kneeboard pages.

In **Display**, enable **Attack range**. Filter by coalition or category, or use **Pick group** and select a unit while panning. Set each side’s color and opacity independently. **Terrain masking** controls the shaded area separately.

- A nominal circle represents the available reference radius. No known radius means no estimated circle.
- A 2D projection can include locations visible only at higher altitudes. Use **Ground visibility · Set altitude** to inspect a specific height above the ground.
- For a moving view, wait for the detailed overlay before reading a boundary. Areas with no terrain data remain unknown.
- Ground sampling, target height, sensor behavior and mission state can all affect the result. The overlay is a visualization for simulation use. It does not determine actual detection or engagement in DCS.

<a id="help"></a>

## 8. Troubleshooting

| Symptom | What to check |
| --- | --- |
| Empty map or missing buildings | DCS installation root, installed theater and **Display** filters |
| Missing airfield list, generic icons or missing loadout editor | [Optional local data](Install.en.md#data) |
| No recorded changes after reopening | Click **Apply waypoint**, save the project, and reopen the `.knee.json` file |
| Host connected but no updates | Confirm the active profile, bridge status, running mission and pause state |
| Guest cannot join | Confirm sharing is active, the correct TCP address and port are reachable, and the invitation remains valid |
| English UI but original names remain | Player names, unit identifiers, mission content and user notes are intentionally preserved |

<a id="sources"></a>

## Illustration credits

The app rendered the Black Sea coast near [Batumi](https://www.geodatos.net/en/coordinates/georgia/batumi), [Gonio](https://mapcarta.com/13574620) and [Khelvachauri](https://en.wikipedia.org/wiki/Khelvachauri), Georgia, from [Mapzen Terrain Tiles](https://registry.opendata.aws/terrain-tiles/) accessed on 28 December 2026. SRTM & GMTED2010 data courtesy of the U.S. Geological Survey. Bathymetry from NOAA ETOPO1. [Attribution details](https://github.com/tilezen/joerd/blob/master/docs/attribution.md). Routes, groups, clocks, trails and ranges are simulated.

For map and data attribution, see the [reference notes](Guide.zh-CN.md#sources).
