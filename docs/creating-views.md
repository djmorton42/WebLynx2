# Creating views

A view is an ordinary web page. WebLynx2 serves its files as they are. The page's JavaScript fetches the current race from WebLynx2 several times a second and redraws the page. You need only HTML, CSS and JavaScript. You don't need to build or compile anything, and you don't need to restart WebLynx2 to see changes to a page.

This guide assumes you know basic HTML, CSS and JavaScript, and what an HTTP API is.

## What makes a folder a view

Each view is a folder inside the views folder. A folder is a view if it contains a file named `template.html`.

```
Views/
├── view.yaml               shared properties for all views
├── shared/
│   └── weblynx-helpers.js  helper library
├── example/
│   ├── template.html       required: the page
│   ├── description.txt     optional: shown on the /views page
│   ├── view.yaml           optional: this view's own properties
│   ├── styles.css          any other files: CSS, images, fonts, scripts
│   └── logo.png
└── lap_board/
    └── ...
```

- The folder name is the view's address: `http://<address>:5001/views/lap_board`. WebLynx2 also turns it into a display name on the `/views` page, for example "Lap Board".
- Any other file in the folder is served at its own path, for example `/views/lap_board/styles.css`. Use these absolute paths in your HTML.
- `shared/` holds files that every view can use. It has no `template.html`, so it isn't a view.
- WebLynx2 skips folders whose names start with a dot.

## Build a lap board, step by step

This example shows a large lap count for every lane, like a lap counter beside a track.

![The lap board view](images/lap-board.png)

### 1. Create the folder

Create `Views/lap_board/`. If you serve your own views folder (see `ViewsDirectory` in the [README](../README.md#use-your-own-views-folder)), create it there instead.

### 2. Write `template.html`

```html
<!DOCTYPE html>
<html>
<head>
  <meta charset="utf-8">
  <title>Lap Board</title>
  <link rel="stylesheet" href="/views/lap_board/styles.css">
</head>
<body>
  <header>
    <h1 id="meet-title"></h1>
    <div id="clock">0:00.0</div>
  </header>
  <div id="event-name"></div>
  <div id="racers"></div>

  <script src="/views/shared/weblynx-helpers.js"></script>
  <script>
    function render(data, error) {
      if (error || !data) {
        return; // WebLynx2 is not reachable; keep showing the last data
      }

      WebLynx.applyMeetIdentity(data, "meet-title");
      document.getElementById("clock").textContent = WebLynx.formatRaceTime(data.currentTime);
      document.getElementById("event-name").textContent = data.event ? data.event.eventName : "";

      const config = data.viewConfig;
      const container = document.getElementById("racers");
      container.innerHTML = "";

      for (const racer of WebLynx.getActiveRacers(data.racers)) {
        const laps = WebLynx.formatLapsDisplay(
          racer.delayedLapsRemaining,
          data.status,
          data.halfLapModeEnabled,
          racer.hasFirstCrossing,
          config.lapBoard.finishedText);

        const row = document.createElement("div");
        row.className = "racer";
        row.style.borderLeftColor = WebLynx.getLaneColor(config, racer.lane);
        row.innerHTML =
          '<span class="lane">' + racer.lane + '</span>' +
          '<span class="name">' + WebLynx.escapeHtml(racer.name) + '</span>' +
          '<span class="laps">' + laps + '</span>';
        container.appendChild(row);
      }
    }

    function updateRaceData() {
      WebLynx.updateRaceData(render, "lane");
    }

    WebLynx.startAutoUpdate(updateRaceData, 250, "lane", "fastUpdateInterval");
  </script>
</body>
</html>
```

What the script does:

- `WebLynx.startAutoUpdate` calls `updateRaceData` straight away, then again after each update finishes. It waits 250 ms between updates until the first response arrives. After that it uses the `fastUpdateInterval` property from `view.yaml`, which is 50 ms in the stock file. Use `"slowUpdateInterval"` (500 ms) for pages that don't show a running clock.
- `WebLynx.updateRaceData` fetches `/api/race/race-data?sortBy=lane` and passes the result to `render`. If the request fails, it calls `render(null, error)`.
- `render` redraws the page from the data. The helpers format the clock and lap counts and look up the lane colour.

Use `WebLynx.escapeHtml` whenever you insert text from FinishLynx with `innerHTML`, or use `textContent` instead.

### 3. Write `styles.css`

```css
body {
  margin: 0;
  padding: 24px;
  background: #111;
  color: #fff;
  font-family: Arial, sans-serif;
}

header {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
}

#clock {
  font-size: 48px;
  font-variant-numeric: tabular-nums;
}

#event-name {
  margin-bottom: 16px;
  color: #aaa;
}

.racer {
  display: flex;
  gap: 16px;
  align-items: center;
  padding: 8px 12px;
  margin-bottom: 6px;
  background: #222;
  border-left: 12px solid #333;
  font-size: 32px;
}

.lane { width: 40px; color: #aaa; }
.name { flex: 1; }
.laps { font-size: 48px; font-weight: bold; }
```

### 4. Add a property in `view.yaml`

The template reads `config.lapBoard.finishedText`. That value comes from a property, which the operator can change in the WebLynx2 window without editing the page. Create `Views/lap_board/view.yaml`:

```yaml
properties:
  - key: lapBoard.finishedText
    type: string
    value: FIN
    help: What a competitor's row shows once they have finished.
```

### 5. Add `description.txt` (optional)

One line of text, shown under the view's name on the `/views` page:

```
Large lap counts for every lane, for a screen beside the track.
```

### 6. Try it

Open `http://localhost:5001/views/lap_board`. The `/views` page lists new folders straight away. The WebLynx2 window finds new views and new properties when it starts and each time you click **Save changes**. Restart WebLynx2 if the new view or its property doesn't appear in the window.

After that, edit the HTML or CSS and reload the browser. WebLynx2 reads the files from disk on every request.

## Properties (`view.yaml`)

Properties are settings that views read and that the operator edits on the Views page of the WebLynx2 window.

```yaml
properties:
  - key: laneColors.1
    type: color
    value: '#ffff00'
    help: Colour for lane 1.
  - key: sortOrder
    type: enum
    options: [place, lane]
    value: place
```

Each property has:

| Field | Meaning |
| --- | --- |
| `key` | The property name. A dot creates a nested object: `laneColors.1` becomes `viewConfig.laneColors["1"]`. |
| `type` | How the window edits it: `string`, `integer`, `boolean`, `color` (colour picker) or `enum` (drop-down list). |
| `value` | The current value. Quote colours, because `#` starts a comment in YAML. |
| `options` | For `enum` only: the allowed values. |
| `help` | Optional. Shown when the operator hovers over the **?** next to the property. |

Where properties come from:

- `view.yaml` at the top of the views folder holds shared properties. The stock file defines lane colours (`laneColors.N`, `laneStrokeColors.N`), lane colour names (`laneColorNames.N`), `defaultLaneColor`, `defaultStrokeColor`, `fastUpdateInterval` and `slowUpdateInterval`.
- A view's own `view.yaml` adds properties, or overrides shared ones.

**All properties share one list.** WebLynx2 merges every `view.yaml` into a single set of keys, and every view receives all of them. If two views define the same key, one value wins for both. Give each view's own keys a unique prefix, such as `lapBoard.` in the example above.

In the browser, properties arrive in two forms on every response:

- `data.viewConfig` is nested (`viewConfig.lapBoard.finishedText`). Values that look like `true`/`false` or numbers are converted, so `"50"` arrives as the number `50`. This applies to `string` properties too: a string property set to `10` arrives as a number.
- `data.keyValues` is a flat object of strings (`keyValues["lapBoard.finishedText"]`).

`viewConfig` also contains `meetTitle` and `eventSubtitle`, the event title and subtitle from the Settings page.

## The race data API

Views use one endpoint:

```
GET /api/race/race-data?sortBy=place
```

`sortBy` is `place` (the default) or `lane`. To see a live example, open `http://localhost:5001/api/race/race-data` in a browser while WebLynx2 is running.

Top-level fields:

| Field | Meaning |
| --- | --- |
| `currentTime` | The race clock, as a time string such as `"00:00:37.8000000"` |
| `status` | `0` not started, `1` running, `2` finished |
| `event` | `eventName`, `eventNumber`, `roundNumber`, `heatNumber`, `wind` and other FinishLynx header fields |
| `racers` | One entry per competitor or team (see below) |
| `announcementMessage` | The FinishLynx scoreboard message, or the override from the Announcements page while one is on air |
| `halfLapModeEnabled` | Always `true`. The lap helpers expect it. |
| `viewConfig`, `keyValues` | Properties (see above) |
| `lastUpdated` | When WebLynx2 last received data |

Fields on each racer:

| Field | Meaning |
| --- | --- |
| `lane`, `id`, `name`, `affiliation` | From the FinishLynx start list |
| `roster` | Relay team members: `{ id, firstName, lastName }`. Usually empty. See [Relay rosters](../README.md#relay-rosters). |
| `placeText` | Place as FinishLynx sends it (`"1"`, `"2"` or a code such as `"DNF"`) |
| `cumulativeSplitTime`, `lastSplitTime`, `bestSplitTime` | Split times |
| `lapsRemaining` | Laps remaining as FinishLynx reports it |
| `delayedLapsRemaining` | The same count, held back by the **Delayed lap display** setting |
| `finalTime` | Finish time, once the competitor has finished |
| `hasFinished`, `hasFirstCrossing` | Whether the competitor has finished, and whether they have crossed the line at least once |
| `reactionTime`, `speed`, `pace`, `deltaTime` | Other FinishLynx values, often empty |

Times are strings in `hh:mm:ss.fffffff` form, or `null`. Use the helper functions below to show them. Don't show lap counts as they arrive: pass them through `WebLynx.formatLapsDisplay`, which turns the FinishLynx count into the number a lap counter shows and handles half laps and finished competitors.

Other endpoints:

| URL | Response |
| --- | --- |
| `/api/unofficial_results/latest` | The newest race from the unofficial results folder |
| `/api/unofficial_results/info` | A summary of every race in that folder |
| `/api/unofficial_results/race/{raceNumber}` | One race from that folder |
| `/api/race/current` | The full internal race state, for troubleshooting |

## Helper library

`/views/shared/weblynx-helpers.js` defines a global `WebLynx` object. The most useful functions:

| Function | What it does |
| --- | --- |
| `startAutoUpdate(fn, ms, sortBy, intervalKey)` | Calls `fn` repeatedly. Uses the interval in the property named `intervalKey` once it is known. |
| `updateRaceData(callback, sortBy)` | Fetches race data and calls `callback(data)`, or `callback(null, error)` on failure |
| `formatRaceTime(t)` | Race clock to one decimal place: `00:37.8` |
| `formatTime(t)` | Split or final time to thousandths: `00:33.684` |
| `formatLapsDisplay(laps, status, halfLap, hasFirstCrossing, finishedText)` | Lap count as a lap counter shows it |
| `getLaneColor(config, lane)`, `getStrokeColor(config, lane)` | Lane colour and text-outline colour from the `laneColors` and `laneStrokeColors` properties |
| `getActiveRacers(racers)` | Racers that have a lane |
| `applyMeetIdentity(data, titleId, subtitleId)` | Puts the event title and subtitle into the elements with those IDs |
| `escapeHtml(text)` | Makes text safe to insert with `innerHTML` |
| `delayRaceData(callback)` | Delays a view to match a late video picture (see below) |

The file has more functions, such as relay colour lookup and a smooth race clock. Each one has a comment that describes it.

## Tips

**Broadcast overlays.** Broadcast software with HTML sources, such as OBS, usually shows a transparent page background as transparent, so the video shows through. Set `background: transparent` on `body` and design the page at the size of your video, for example 1920×1080. Pages for a TV or display don't need a transparent background.

**Delayed lap counts.** Use `delayedLapsRemaining` for anything competitors can see while racing. Use `lapsRemaining` if you want the count to change the moment a competitor crosses the line.

**Matching a delayed video feed.** If an overlay sits on top of camera video that arrives late, for example through an HDMI encoder, add `videoDelayMs` (an integer, in milliseconds) to the shared `view.yaml`. Then wrap your callback once:

```javascript
const render = WebLynx.delayRaceData(function (data, error) {
  // draw the page
});
function updateRaceData() { WebLynx.updateRaceData(render, "place"); }
```

The view then shows the race as it was `videoDelayMs` ago, up to 30 seconds. Views without the wrapper stay live. Keep `videoDelayMs` in the shared file only, so every overlay uses the same delay.

**Keeping your views separate.** You can keep your views in their own folder or Git repository and point `ViewsDirectory` in `appsettings.json` at it. That folder must have its own `shared/weblynx-helpers.js`, because `/views/shared/` is served from whichever views folder is in use. Copy the file from WebLynx2's `Views/shared/`. You can extend your copy, and you can add other shared files such as fonts, logos or common scripts.

For a real-world example, see the [Speed Skating Ontario view package](https://github.com/djmorton42/WebLynx2-Sso-View-Package). It has 18 views that cover a full competition: race overlays, a lap counter, start lists and results boards, an unofficial-results board, title cards and "video review in progress" style placards. It shares fonts, logos and common scripts in its `shared/` folder. Views that need their own settings, such as the lap counter, have their own `view.yaml`. Its `shared/weblynx-helpers.js` is an extended copy of the stock file.

**Testing without a race.** The `/views` page and your HTML and CSS work without FinishLynx. To see real data, connect FinishLynx and run a race in it, or watch the **Live race** page in WebLynx2 while you work.
