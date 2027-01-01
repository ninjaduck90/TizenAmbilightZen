# Configuration

TizenAmbilight reads its settings from three places:

1. The **Ambilight Settings app on the TV** (from build v8). It stores what you change in
   `settings.json` in the service package's `shared/trusted` directory. The service applies a change within about a second,
   and the values survive restarts, reinstalls and updates.
2. **`config.json`**, bundled into the TPK at build time (or filled in by the Apps2Samsung install
   form). It is read at startup and again whenever `settings.json` changes.
3. The **live control channel**, an optional URL the app polls every 250 ms. It changes settings while
   the app runs, without a rebuild or reinstall, and is never saved.

Precedence: Tizen app preference (none are set today) > `settings.json` > `config.json` > built-in
default. A live control token overrides all of them until the same setting is changed in the Settings
app or the service restarts. The startup log and every telemetry report record which files were loaded
(`config_source`, `user_settings_source`).

## Settings app on the TV

Open **TizenAmbilightZen Settings** from the TV's app list. It follows the TV's own settings menu: categories
on the left, settings on the right, a short explanation at the bottom of the screen. Use the arrow
keys to move, **OK** to change a setting, and **Back** to go back or close.

The pages and what every setting does: [Settings guide](settings-guide.md).

* **Every change is saved at once.** Sliders save while you move them, so you can judge the strip
  live. The IP address is typed with the number keys or changed with Up/Down, and saved on OK.
* **Edge Colour Test** turns the strip into top = red, right = green, bottom = blue, left = yellow while
  the LED Strip page is open. It needs only the WLED IP address. Change the edge counts, Start Position
  and Direction until each colour sits on its edge. Leaving the page or the app ends the test.
* **Reset Settings** deletes `settings.json`, so the values from `config.json` apply again.
* Settings the app does not show (`gain`, `floor`, `punch`, ...) still come from `config.json`.
* The app also starts the service, in case `on-boot` did not.

## config.json

Copy `TizenAmbilightZen/config.example.json` to `TizenAmbilightZen/config.json`, edit it, and build.
`config.json` is gitignored, so your LAN addresses never reach git. A minimal file looks like this:

```json
{
  "wledIp": "192.168.1.50",
  "ledCount": 96,
  "mapOffset": 40
}
```

Rules:

* The file is one flat JSON object; values are strings, numbers or booleans.
* `true`/`false`, `1`/`0` and `"1"`/`"0"` all work for on/off settings.
* Keys that start with `_` are ignored, so `"_comment": "..."` works as a comment.
* A malformed file is ignored **as a whole** (not half-applied) and reported as `config_source:
  "error: ..."` in the startup log. Every setting then falls back to its default.

### Older-TV hardware sampler

For the verified S95B/Tizen 6.5 path, set `"captureBackend": "ppi"` in `config.json`.
No full-frame library is required. The sampler discovers complete `cs_ve`, `ve` and `ppi_ve`
function families; on Tizen below 7 it prefers `cs_ve`, otherwise it preserves the reference
TV's `ppi_ve` preference. A family with a failed or implausible condition response is not used.
The existing default remains `"video_plane"`; sampler selection is explicit, except for the
existing automatic DRM fallback.
The live token `backend=2` selects the same sampler for the current process only; live controls
do not write `config.json`. Persist `"captureBackend": "ppi"` for the next launch.

Start with `"ppiZones": 12` and `"ppiSettleMs": -1`. On the S95B each spot refreshes about
8 times/s between bar probes. Higher `targetFps` renders smoothing more often but does not
increase measurement freshness. Telemetry's `ppi.api_family`, `ppi.symbols`,
`ppi.samples_per_s_window` and `ppi.per_zone_refresh_hz` expose the actual backend and rate.
`platform_version` and `process_pointer_bits` describe the runtime.

Merge the following into your private settings alongside your own `wledIp`, `ledCount` and
mapping. Do not copy one installation's addresses or physical strip layout into shared defaults.

```json
{
  "captureBackend": "ppi",
  "ppiZones": 12,
  "ppiSettleMs": -1,
  "targetFps": 25,
  "adaptiveGamma": 0,
  "gamma": 1,
  "black": 0,
  "punch": 0,
  "staleMs": 0
}
```

These are the neutral colour/motion settings used for S95B validation, not required global defaults
or a colour calibration. Sampler RGB bypasses the plane's `hdr`/`gamut` processing. Keep the
TV-reported settle delay unless freshness has been measured on the target firmware.
The current Apps2Samsung catalog form does not expose backend selection; for this setup, build a
local TPK with your private `config.json`, then re-sign it using a
[partner profile](development.md#sdk-free-signing-with-apps2samsung-cli).

### Getting the LED mapping right

Zones run **clockwise from the screen's top-left corner, as seen from the front**. Two settings place
your strip on that ring:

* **`mapOffset`**: where the strip's **first LED** sits, counted in LEDs clockwise from the top-left
  corner. If the strip starts at the top-left corner, it is `0`. If it starts at the bottom-left
  corner of a 23 + 13 + 24 + 13 layout, it is `23 + 13 + 24 = 60`.
* **`mapReverse`**: `1` if the strip runs counter-clockwise (seen from the front) from its first LED.

To check the result, turn on **Edge Colour Test** on the Settings app's LED Strip page, or send
`test=1` on the control channel. The strip then shows top = red, right = green, bottom = blue,
left = yellow. Adjust Start Position and Direction in the app (stored at once), or `map=` and `rev=`
live on the control channel and then copy the values into `config.json`.

By default the zones are spread over the edges in proportion to the screen shape (a 16:9 screen with
73 zones gets 23 + 13 + 24 + 13). If your strip differs, for example a shorter bottom run because of
the stand, set all four of `ledsTop`, `ledsRight`, `ledsBottom` and `ledsLeft`. Their sum becomes the
zone count.

### All settings

| key | default | meaning |
|---|---|---|
| **Strip** | | |
| `wledIp` | *(empty)* | WLED controller IPv4 address. **Empty means nothing is sent.** Updated in `settings.json` when the same WLED is found at a new address. |
| `wledPort` | `21324` | WLED UDP realtime port |
| `wledTimeout` | `1` | seconds WLED stays in live mode after the last frame (DRGB timeout byte) |
| `ledCount` | `73` | LEDs on the strip, max 490 (one DRGB datagram). Set this. |
| `zoneCount` | = `ledCount` | screen zones. Fewer than `ledCount` leaves the extra LEDs black. |
| `ledsTop` / `ledsRight` / `ledsBottom` / `ledsLeft` | `0` (auto) | zones per edge. Only used when all four are at least 1 and the sum is at most 490; the sum then replaces `zoneCount` and raises `ledCount` to at least the sum. |
| `mapOffset` / `mapReverse` | `0` / `0` | where the strip starts and which way it runs (see above) |
| `outputEnabled` | `true` | master switch for UDP output |
| **Colour and tone** | | |
| `hdr` | `1` | decode the plane as PQ (HDR). Set `0` only if your TV delivers SDR. |
| `gamut` | `1` | convert BT.2020 to BT.709 for the LEDs |
| `peak` | `203` | nits that map to full scale (100–4000) |
| `adaptiveGamma` | `1` | scene-adaptive tone curve |
| `gammaMin` / `gammaMax` / `adaptTau` | `1.15` / `1.6` / `2.0` | its range and time constant (s) |
| `gamma` | `1.5` | manual curve, used when `adaptiveGamma` is `0`. This is the brightness dial. |
| `gain` | `1.0` | straight multiplier. Above 1 it clips; prefer `gamma`. |
| `black` | `12` | black crush: zone levels at or below this go to 0 |
| `saturation` | `1.0` | chroma scale; preserves hue (picture path) |
| `ppiSaturation` / `ppiSpatial` | `1.0` / `0.5` | colour intensity and neighbour blend on the streaming (DRM sampler) path |
| `whiteR` / `whiteG` / `whiteB` | `1` / `1` / `1` | per-channel white balance |
| `colourPreset` / `yellowFix` | `0` / `0` | *Colour Style* (1 Natural, 2 Vivid, 3 Intense, 0 Custom) and *Yellow Correction*, see the [settings guide](settings-guide.md#colours-page) |
| **Motion** | | |
| `alpha` | `0.25` | EMA smoothing for small changes (lower = smoother) |
| `alphaFast` / `alphaCut` | `0.75` / `18` | faster smoothing used when the frame delta exceeds `alphaCut` (scene cuts) |
| `videoGlide` / `videoCut` / `videoCalm` | `1` / `40` / `3` | per-zone glide on the picture path (`0` = the older `alphaFast` smoothing), its scene-cut threshold and still-picture calm |
| `spatial` | `0.50` | blend between neighbouring zones |
| `punch` / `punchFrames` | `0.15` / `5` | brief brightness overshoot on a cut |
| `floor` | `0` | minimum zone level. 0 keeps true blacks. Must exceed `black` to have any effect. |
| `staleMs` / `staleLevel` | `6000` / `0.35` | fade to this level after the picture has been frozen this long |
| `stillOffMs` | `120000` | light off after the picture has not moved this long (0 = never; video plane only) |
| `targetFps` | `25` | frame-rate cap (0 = "Unlimited", stops at 60) |
| **Sampling** | | |
| `bandFrac` | `0.08` | depth of the sampled border band, as a fraction of the frame (0.02-0.5; Settings app: *Edge Depth*, 3-30 %) |
| `zoneSample` | `3` | pixel stride inside a zone (1 = every pixel) |
| `bars` | `1` | black-bar detection (pillarbox columns) |
| `barRows` | `0` | also detect letterbox rows (false positives on the reference TV) |
| `barThresh` / `barHold` | `18` / `8` | bar luma threshold; frames before adopting a new crop |
| **Helpers and diagnostics** | | |
| `controlUrl` | *(empty)* | live control channel URL, e.g. `http://192.168.1.10:8792/control` |
| `probeEndpoint` | *(empty)* | telemetry collector base URL, e.g. `http://192.168.1.10:8791` |
| `statsIntervalSec` | `5` | telemetry interval |
| `webPanel` / `webPin` / `webPort` | `0` / *(empty)* / `8790` | *Web Panel*: the settings in the browser at `http://<TV address>:8790`. Needs a PIN of six digits, written as text (`"012345"`); without one the port stays closed. See [SECURITY](../SECURITY.md). |
| `apiEnabled` / `apiToken` | `0` / *(empty)* | *Home Assistant*: the local API on the same port as the web panel (`webPort`). The token has 16 to 64 letters, digits, `-` or `_`; without one the API stays closed. See the [guide](home-assistant.md). |
| `mqttEnabled` / `mqttHost` / `mqttPort` / `mqttUser` / `mqttPassword` / `mqttId` | `0` / *(empty)* / `1883` / *(empty)* / *(empty)* / *(random)* | *MQTT*: every light setting in Home Assistant. The broker needs a private IPv4 address. Without a user name the TV logs in without one. See the [guide](mqtt.md). |
| `zoneHexAll` | `0` | report every zone's colour in telemetry, not a 12-zone sample |
| `powerStateUrl` | `http://127.0.0.1:8001/api/v2/` | the TV's own power-state API |
| `captureBackend` | `video_plane` | `video_plane` or `ppi` (force the DRM-fallback sampler; normally it engages by itself, see [DRM fallback](how-it-works.md#drm-fallback)) |
| **DRM fallback** (only used while the plane is DRM-withheld, or with `captureBackend` `ppi`) | | |
| `ppiPreset` / `videoPreset` | `2` / `0` | *Style* for streaming and for HDMI / PS5: 1 Calm, 2 Balanced, 3 Lively, 4 Responsive, 0 Custom (the single values). `videoPreset` also drives the sampler in Game Mode. |
| `ppiAlpha` / `ppiCutAlpha` / `ppiAlphaCut` / `ppiDespike` / `ppiDeadband` / `ppiPunch` / `ppiGlide` | `0.12` / `0.25` / `60` / `1` / `3` / `0` / `1` | motion values for streaming, used when `ppiPreset` is `0`; see the [settings guide](settings-guide.md#streaming-page-protected-apps) |
| `ppiZones` | `24` | spots measured round the screen edge, 4-73. More = finer picture, slower per-spot refresh (24 is about 4-5 Hz, 8 is about 12-15 Hz on the reference TV). Also in the Apps2Samsung form as an optional field. |
| `ppiSettleMs` | `-1` | wait between arming a measure slot and reading it. `-1` (or `0` from the Settings app) = **Auto**: starts at the settle time your TV reports and only goes shorter after an on-TV test on a still picture passes; later checks add 1 ms on early reads, 2 ms when in doubt, and never lower it again. A fixed number turns Auto off. Not used in Game Mode (see `ppiGameSettleMs`). Background: [findings](findings-s90h.md#measure-wait-streaming). |
| `ppiFocusMotion` | `0` | one of the two measure slots follows the spot that changes most (always on in Game Mode) |
| `ppiDarkDetail` | `0` | in dark areas each point also measures two spots beside it and shows the average |
| `ppiBars` | `1` | black-bar detection on the sampler path (bars are reset when another app takes over or Game Mode starts) |
| `ppiColourAreas` / `colourAreas` | `0` / `0` | *Colour Areas* for streaming (0 Detailed, 1 Grouped) and for HDMI / PS5 (0 Detailed, 1 Grouped, 2 Dominant; Dominant acts as Grouped on the sampler) |
| `ppiNotReadyFallback` | `0` | *Light in App Menus*. `0`: the strip goes dark after 1.5 s of `rc=-1` (app menus such as Netflix browse pages) while the sampler runs. `1`: long `rc=-1` right after video frames engages the sampler, so menus stay lit. |
| `ppiGameSettleMs` | `0` | Game Mode wait (TV reports low input lag on every reading), 10-60 ms. `0` = **Auto**: the value measured for the model (S90H: 34 ms), else a safe 40 ms; a motion check adds 1-2 ms on early reads while playing. See [findings](findings-s90h.md#measure-wait-game-mode). |
| `menuFadeMs` | `500` | fade-out when a film ends in an app menu (*Light in App Menus* off), 0-1000 ms. `0` = straight off. |

`alpha` is applied **per frame**, not per unit of time, so its effective smoothing changes with the
frame rate.

---

## Live control channel

When `controlUrl` is set, the app GETs it every 250 ms and applies the body: comma-separated tokens.
`tools/control-server.py` serves that body from a local file:

```bash
python3 tools/control-server.py --bind 192.168.1.10      # this computer's LAN address
echo "run,test=1" > /tmp/amb-control                       # show the edge test pattern
echo "run,map=40,rev=0,test=0" > /tmp/amb-control
echo pause > /tmp/amb-control                              # stop all capture calls
```

**Tokens are one-shot assignments.** A token that is absent keeps its last value for the life of the
process. Write a body containing everything you want to keep, and read the state back from telemetry
rather than trusting the body.

**Values are numbers only.** The parser runs a numeric `TryParse` and skips anything that fails, so a
string-valued token is dropped silently. NaN and Infinity are rejected explicitly.

| token | range | effect |
|---|---|---|
| `pause` / `run` | | stop / resume making capture calls (the app stays alive) |
| `test` | 0/1 | four-edge colour test instead of the picture |
| `map` / `rev` / `leds` | −4096–4096 / 0/1 / 4–490 | `mapOffset` / `mapReverse` / `ledCount` |
| `alpha` / `afast` / `acut` | 0.02–1 / 0.02–1 / 0–200 | smoothing |
| `gamma` / `gain` / `black` | 1–4 / 0.1–8 / 0–200 | tone curve |
| `ag` / `gmin` / `gmax` / `atau` | 0/1 / 0.5–3 / 0.5–4 / 0.2–60 | adaptive gamma |
| `sat` / `hdr` / `gamut` / `peak` | 0–4 / 0/1 / 0/1 / 100–4000 | colour |
| `spatial` / `punch` / `floor` | 0–1 / 0–1 / 0–255 | ambience |
| `stale` / `stalevel` | 0–600000 ms / 0–1 | stale-picture fade |
| `bars` / `brows` / `bthr` | 0/1 / 0/1 / 4–80 | black-bar detection |
| `zs` / `fps` | 1–8 / 0–120 | zone stride, frame cap |
| `cw` / `ch` | 64–960 / 64–540 | video-plane request size |
| `backend` | 0/2 | 0 = video plane (automatic fallback on DRM), 2 = independent hardware sampler (S95B primary source or forced fallback) |
| `pz` / `psleep` / `ppibars` | 4-73 / -1-200 / 0/1 | Hardware sampler: spots measured, settle ms (-1 = TV-reported), crop spots to the picture when letterboxed |
| `ppigrid` / `pfresh` | 1 / 1 or 2 | Hardware-sampler diagnostics, read-only: 32x18 thumbnail into telemetry; freshness test at several settle times |
| `zhex` | 0/1 | report every zone in telemetry |
| `dump` | 1 | send the next video-plane frame's raw planes to the collector; unavailable in sampler mode |
| `shutdown` | 1 | run the shutdown path (blackout, log flush) and exit |

A sticky `pause` is possible: if the control host dies while the body says `pause`, the app stays
paused. That is deliberate. Resuming on a timeout could start a capture while an install is about to
kill the app, and that wedges the scaler, which is worse than a dark strip.

See [SECURITY.md](../SECURITY.md) before exposing either helper: both are unauthenticated by design.
