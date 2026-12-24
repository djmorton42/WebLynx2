# WebLynx2

WebLynx2 turns FinishLynx scoreboard output into web pages. It works with any sport that FinishLynx times. It receives the race clock and live results from FinishLynx and serves them as HTML pages and a JSON API. Any device with a web browser on the same network can show a page, such as a TV, a laptop or a tablet. Broadcast software that supports HTML sources, such as OBS, can also use a page as an overlay. You only need broadcast software if you want to put views over video.

Common uses:

- A lap counter on a TV beside the track or course
- A start list or results board
- An overlay for a livestream or video recording

Each page is called a **view**. WebLynx2 comes with one example view. You can write your own views in HTML, CSS and JavaScript. See [Creating views](docs/creating-views.md).

WebLynx2 was first built for speed skating, so some examples and screenshots come from skating races. You can use it with any FinishLynx event. To see how one organization uses it, look at the [Speed Skating Ontario view package](https://github.com/djmorton42/WebLynx2-Sso-View-Package).

![The WebLynx2 window during a race](docs/images/live-race.png)

## How it works

```
FinishLynx ──clock (port 8080)───▶ ┌──────────┐ ──HTTP (port 5001)──▶ browsers / broadcast software
           ──results (port 8081)─▶ │ WebLynx2 │
                                   └──────────┘
```

FinishLynx sends data to WebLynx2 the same way it sends data to a network scoreboard. It needs two scoreboard devices: one for the running time and one for results. WebLynx2 combines the two feeds into a single race. Views fetch that race from WebLynx2 several times a second and redraw themselves.

## Install

Download the zip for your computer from the [Releases page](https://github.com/djmorton42/WebLynx2/releases):

- `WebLynx2-vX.Y.Z-win-x64.zip` for Windows
- `WebLynx2-vX.Y.Z-macos-x64.zip` for macOS

Unzip it anywhere. You don't need to install .NET. The folder contains:

| File | Purpose |
| --- | --- |
| `WebLynx2.exe` (Windows) or `WebLynx2` (macOS) | The program |
| `appsettings.json` | Settings. The window saves its changes here. |
| `Views/` | The views WebLynx2 serves |
| `WebLynx.lss` | The FinishLynx scoreboard script |

## Set up FinishLynx

### 1. Install the scoreboard script

Copy `WebLynx.lss` into the FinishLynx program folder, which already holds many other `.lss` files. Restart FinishLynx if `WebLynx.lss` doesn't appear in the Script list.

### 2. Create two scoreboard devices

In FinishLynx, choose **Scoreboard → Options → New** twice. Both devices use these settings:

- **Script:** `WebLynx.lss`
- **Code Set:** Unicode
- **Serial Port:** Network (connect)
- **IP Address:** `127.0.0.1` if WebLynx2 runs on the FinishLynx computer. Otherwise use an address from the WebLynx2 Settings page.

Then set up each device as follows.

**Running time device** (for example, "WebLynx Clock"):

- **Port:** `8080`
- **Running Time:** Normal
- **Results:** Off
- **Options** (beside Running Time): check **Send results if armed** and leave the others unchecked
- Uncheck every **Auto Break** setting

![FinishLynx scoreboard options for the running time device](docs/images/finishlynx-clock.png)

**Results device** (for example, "WebLynx Results"):

- **Port:** `8081`
- **Running Time:** Off
- **Results:** Auto
- **Paging:** unchecked
- **Time Precision:** Thousandths
- **Options** (beside Results): check **Always send place**, **Include first name** and **Track live results**

![FinishLynx scoreboard options for the results device](docs/images/finishlynx-results-options.png)

The ports must match the Clock port and Results port on the WebLynx2 Settings page.

For races with a half lap, enter the lap count in FinishLynx including the half lap (for example `4.5`). WebLynx2 uses that lap count for laps remaining.

## Use WebLynx2

1. Start WebLynx2.
2. On the **Settings** page, enter the event title and subtitle.
3. Click **Start server**. At the top, Web changes to **Serving** and Clock and Results change to **Waiting**.
4. Once FinishLynx connects, Clock and Results change to **Connected**.
5. Open the views page in a browser: `http://<this computer's address>:5001/views`. The address appears at the bottom left of the window.

### The window

The bar at the top always shows the current race, the running clock, the state of each connection, and the **Start server** / **Stop server** button.

When you change a setting, a bar appears with **Save changes** and **Discard**. Save writes your changes to `appsettings.json` and to the views' `view.yaml` files. Open views pick up saved changes on their next update. You don't need to reload them.

#### Settings

![Settings page](docs/images/settings.png)

- **Event: Title and Subtitle.** Every view receives these, for example to show the name of the competition.
- **Delayed lap display.** FinishLynx lowers a competitor's lap count as soon as they cross the line. This setting is how many seconds views that use the delayed count keep showing the old number. This stops a lap counter from changing while the competitor is still passing it.
- **Server.** The clock, results and web ports. Stop the server to change them. **This computer's addresses** lists the IP addresses to enter in FinishLynx and to use in browsers on other computers.
- **FinishLynx files**
  - **Lynx people file** (optional, specialized). Leave this blank unless you use the relay roster feature described under [Relay rosters](#relay-rosters).
  - **Unofficial results folder.** The folder where FinishLynx writes `.lif` result files. WebLynx2 checks it for new results at the interval set in **Check for new results every**.
  - **File encoding.** The text encoding of the `.lif` files. `ISO-8859-1` matches typical FinishLynx output.
  - **Official results folder** isn't used yet.

#### Live race

Shows what WebLynx2 is receiving: the race, the leader, the current message, and a row for each competitor with place, lane, laps left, delayed laps, split and final time. Check this page to confirm FinishLynx is connected before you put a view on a screen.

#### Views

![Views page](docs/images/views-tab.png)

Lists the views WebLynx2 found. Select a view to see its address. **Copy URL** copies the address and **Open in browser** opens it.

The **Properties** table holds the settings that views read, such as lane colours and how often to update. Select **All properties** to see every property, or a single view to see only its own. **Defined in** shows which `view.yaml` file each value comes from. A property with help text has a **?** next to its name. Hover over it to read the help. Change a value, then click **Save changes**.

#### Announcements

![Announcements page](docs/images/announcements.png)

FinishLynx can send a scoreboard message along with its results. Views that show messages display it.

To replace the FinishLynx scoreboard message on every view, type a message and click **Put on air**. Press Enter to add a second line, for example a French translation. The override stays on air until you click **Clear override**. **Save as favourite** stores the message so you can reuse it later. Click a favourite to load it into the message box.

### Show a view on a screen or in broadcast software

Every view has its own address:

```
http://<address>:5001/views/<view folder name>
```

For example, `http://192.168.1.50:5001/views/example`.

- **On a screen:** open the address full screen in a web browser on any device connected to the same network, for example a smart TV, or a TV with a small computer attached.
- **In broadcast software:** add the address as an HTML or web page source. In OBS this is a **Browser** source. Set its width and height to the size the view was designed for.

Views only update while the WebLynx2 server is running.

![The example view](docs/images/example-view.png)

### Use your own views folder

By default WebLynx2 serves the `Views` folder next to the program. To serve a different folder, such as a set of views made for your organization, close WebLynx2. Then edit `ViewsDirectory` in `appsettings.json`:

```json
"Server": {
  "ResultsPort": 8081,
  "ClockPort": 8080,
  "HttpPort": 5001,
  "ViewsDirectory": "C:\\Meets\\MyViewPackage"
}
```

Use a full path, or a path relative to the program folder. In JSON, write each backslash in a Windows path twice.

## Relay rosters

This is an optional, specialized feature. Most users can skip it.

Normally a relay team arrives from FinishLynx with only a team name. WebLynx2 can also send the names of the team members to views, if the start list follows this convention: the relay entry's first name holds the members' FinishLynx IDs between `|` characters, for example `|104|245|` with the last name `Team Red`.

Set **Lynx people file** on the Settings page to the FinishLynx `Lynx.ppl` file. WebLynx2 looks up each ID in that file and gives views the team name `Team Red` and a `roster` list with each member's name. Entries that don't follow the convention are shown as FinishLynx sends them.

## Troubleshooting

- **Clock or Results stays at Waiting.** FinishLynx hasn't connected. Check that the IP address and port in each FinishLynx scoreboard device match WebLynx2, and that the server is started.
- **A view loads on this computer but not on another.** Use one of the addresses on the Settings page, not `localhost`. Allow ports 5001, 8080 and 8081 through the firewall.
- **A view shows nothing or doesn't update.** Open the browser's developer tools (F12) and check the Console tab for errors. Visit `http://<address>:5001/api/race/race-data` to see the data that views receive.
- **You need to see exactly what FinishLynx sent.** While the server runs, WebLynx2 saves everything it receives to `received_data/clock.dat` and `received_data/results.dat` in the program folder.

## Building from source

WebLynx2 is a .NET 10 desktop app built with Avalonia. You need the .NET 10 SDK.

```bash
dotnet run --project WebLynx2/WebLynx2.csproj     # run
./test.sh                                          # run the tests
./build-dist.sh                                    # build the Windows and macOS zips
```

When you run from source, WebLynx2 reads and saves `WebLynx2/appsettings.json` in the project folder.

## License

See [LICENSE](LICENSE).
