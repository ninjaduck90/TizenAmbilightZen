# Changelog

All notable changes. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and
versions follow the TPK manifest version. `Ambilight.Version` (reported in telemetry) is the build
identifier.

## [1.6.0] - 2027-01-01

### Added
- **Search for WLED** (LED Strip page and setup assistant): lists the WLED controllers in the network to pick from, by mDNS
  and by asking the addresses of the home network. The address can still be entered by hand.
- **A WLED with a new address is found again by itself**, for example after a router change or on a phone hotspot. The app
  remembers the controller's id (its MAC address, in `wled-device.json`), looks for exactly that one when it stops
  answering, and stores the new address. This also works for an address entered by hand.

The search was tested on a Samsung S90H with the WLED in another network than the TV. Finding a WLED again at a new
address was tested on a simulated TV only.

## [1.5.3] - 2026-12-27

There is no 1.5.2: that number was a test build.

### Changed
- **The TV is asked to start the service again when it ends** (`auto-restart`). On a Samsung S90H the service ended once
  while a PS5 was playing, and the light stayed off until the app was opened. The cause is not known.
- **Start with the TV:** after a full restart of the S90H (Tizen 10) the service did not start by itself. The manifest now
  carries Samsung's `allow.bgservice` key, which other projects report as needed for web services on Tizen 10. In one
  test on that TV the service was running after a restart.
- Precautions: spare room behind the picture buffers, buffers are no longer freed while the TV's library may still use
  them, memory is cleaned up earlier, a failed start is tried again.

### Added
- **Last Stop** (Ambilight page, Web Panel, Home Assistant): when the service last ended without being asked to, and
  the reason as far as it is known. Home Assistant also shows the memory of the service and what the TV has left.

## [1.5.1] - 2026-12-27

### Fixed
- **The light stayed on during the TV's screensaver** when a film was paused. The LEDs now fade out once the picture has
  not moved for 2 minutes, when Samsung OLED TVs start their screensaver, and come back when it moves. New setting
  *Light Off on Still Picture* on the HDMI / PS5 page (`stillOffMs`, 0 = off). Not for consoles in Game Mode.

## [1.5.0] - 2026-12-27

### Added
- **MQTT for Home Assistant** (page *MQTT*, off by default): the TV appears in Home Assistant by itself as one device
  with a control for every light setting, plus on/off, pause and status. Off means no thread and no connection; on, it runs on its own
  low-priority thread that the light never waits for. Access settings and the WLED address cannot be
  changed that way. Guide: [docs/mqtt.md](docs/mqtt.md). New keys `mqttEnabled`, `mqttHost`, `mqttPort`, `mqttUser`,
  `mqttPassword`, `mqttId`.
- The Settings app can take text with the TV's on-screen keyboard (MQTT user name and password).

### Changed
- The page list in the Settings app is a little tighter, so that all ten pages fit above the status line.
- Telemetry no longer carries the fields of the screenshot path (`requested_*`, `compress_type`,
  `capture_dir`, `last_file_bytes`, `mean_decode_ms` and similar).
- Greyed-out settings say why and what frees them, for example *Set by Colour Style: Natural*, in the Settings app and
  the Web Panel.

### Removed
- **Picture Source *Screenshot (legacy)*** (`captureBackend: "file"`), a leftover of the original project: it stood
  still while a film was playing. With it went the PNG and JPEG decoders, the keys `requestWidth`, `requestHeight`,
  `compressType` and `jpegQuality`, and the control token `backend=1`. A TV that still has it stored uses
  *Video (recommended)* after the update; nothing needs to be changed.

## [1.4.0] - 2026-12-27

### Added
- **Web Panel** (Settings app, off by default): every page of the Settings app in the browser of a
  phone or PC in the home network, behind a six-digit PIN that is set on the TV. Changes apply at once and
  test patterns can be started from the phone. Off means no thread and no open port; on, it runs on its
  own low-priority thread that the light never waits for. New keys `webPanel`, `webPin`, `webPort`.
- **Local API for Home Assistant and scripts** (page *Home Assistant*, off by default): switch the
  ambilight, pause it so that another source such as Hyperion can use the strip, and read its status. Behind its own
  random token, which opens nothing else; works with or without the Web Panel. Guide with a
  ready-made configuration: [docs/home-assistant.md](docs/home-assistant.md). New keys `apiEnabled`, `apiToken`.

### Changed
- *Ambilight* off now also stops measuring the picture; before, only the sending stopped (with telemetry on it keeps measuring).
- The Settings app takes over values saved elsewhere while it is open, instead of writing its older ones back.

## [1.3.1] - 2026-12-24

### Fixed
- **The light came back 4-6 s late when a film started from an app menu.** While the plane gives no
  picture it is now asked at least every 0.5 s (before: every 2 s), so the light follows after about 1 s.
- **Short gaps in the picture switched the light off for about 5 s** (new in 1.3.0). Only a picture after
  a real app menu (`rc=-1` for 1.5 s or longer, or right after a film) is still held dark for 4 s.
- **Standby:** the sampler stops measuring while the screen is off, and the black is re-sent every second
  instead of every 3 s, so a lost packet no longer lets WLED show its own colour. Turning the TV on in an
  app menu no longer lights the strip (*Light in App Menus* off).
- **Update Rate *Unlimited*** stops at about 60 per second. On the sampler it sent tens of thousands of
  packets per second.
- The TV model and firmware are read again when the TV's own API was not ready at the start. Before,
  Game Mode stayed on the safe 40 ms until the next restart. A stored Measure Wait is no longer
  overwritten while they are unknown.
- The strip stays dark during *Test Measure Wait* instead of falling back to WLED's own colour.
- *Game Mode Measure Wait* no longer offers 1-9 ms, which the service ignored.
- Help texts no longer name pages that 1.3.0 removed.

## [1.3.0] - 2026-12-24

Field-tested on a 2025 Samsung S90H with Netflix, Prime Video and a PS5. Background and measurements:
[docs/findings-s90h.md](docs/findings-s90h.md).

### Added
- **Settings app redesign:** pages *Ambilight*, *LED Strip*, *Colours*, *HDMI / PS5*, *Streaming*,
  *Tests*, *More*. The same *Style* choice (Calm / Balanced / Lively / Responsive / Custom) for HDMI /
  PS5 and streaming (HDMI gains *Responsive*); details under *Show Advanced Settings*. The *Profiles*
  page is gone. All keys are unchanged, so stored values keep working.
- **Auto Measure Wait** (*Measure Wait* = Auto, the new default): starts at the TV-reported settle time
  and only goes shorter after an on-TV test on a still picture passes. Running checks add 1 ms on early
  reads and 2 ms when in doubt, and never lower it again. The value is stored per firmware. A
  *Test Measure Wait* button runs the test on a black and white test picture.
- **Re-read of suspicious sampler values:** a value that jumps far or matches the slot's previous spot is
  read again at the full settle time, and early reads are dropped instead of shown.
- **Game Mode on the sampler** (TVs that withhold the picture in Game Mode, such as the S90H with a
  PS5): detected from the TV's low-input-lag flag. It uses 10 points, Focus on Motion and the HDMI / PS5 Style, colour
  and Colour Areas.
- **Game Mode Measure Wait** (`ppiGameSettleMs`, HDMI / PS5 page, default Auto): Auto uses the value
  measured for the TV model (S90H: 34 ms, measured with a known test video at 60 Hz and in a 120 Hz game) and a safe 40 ms on
  every other TV; a motion check adds 1-2 ms on early reads while playing.
- **Single-point flash filter:** a lone big jump is held until the point's next reading or a neighbour
  confirms it. In Game Mode the point is measured again in the next batch.
- **Streaming black bars** (*Detect Black Bars*, `ppiBars`, default on): finds the edge by its jump,
  handles HDR bars that are not exactly black, and works in dark scenes. Bars are reset when another app
  takes over or Game Mode starts. A paused film on the plane keeps the bars the sampler found.
- **Light in App Menus** (`ppiNotReadyFallback`, default off): the strip fades out (`menuFadeMs`, 0.5 s)
  about 1.5 s after an app menu appears (1.0 s after an app change), and a picture right after a menu must last 4 s before
  it lights the strip. On keeps menus lit.
- **Colour Areas** (`colourAreas` / `ppiColourAreas`, default *Detailed*) for HDMI / PS5, and Detailed /
  Grouped for streaming: *Grouped* lights neighbouring areas with similar colours as one calm block and
  keeps strong colour edges; *Dominant* (HDMI only, acts as Grouped in Game Mode on the sampler) shows
  each block's strongest colour instead of the average.
- **Focus on Motion** (`ppiFocusMotion`, streaming, default off; always on in Game Mode): one of the two
  measuring slots follows the spot that changes most, so moving edges are measured several times as
  often and calm spots half as often.
- **Dark Detail** (`ppiDarkDetail`, default off; streaming and Game Mode on the sampler): in dark areas
  each point also measures two spots beside it and shows the average, so faint lights in star fields and
  night skies glow steadily instead of being missed. Same number of readings; dark areas react about
  half a second slower.
- Telemetry (only with `probeEndpoint` set): sampler engage mode, plane return-code history, foreground
  app, Auto Measure Wait state, per-batch timing, flash counters.

### Changed
- The streaming *Measure Wait* (`ppiSettleMs`, token `psleep`) no longer applies in Game Mode, which has
  its own setting.
- Per-zone glide on the sampler speeds up only after two agreeing readings and slows again on a change
  of direction or near the target.
- The bar probe runs in small batches between normal readings, so the strip no longer freezes for about
  a second every few seconds.
- The *Streaming* test patterns measure like the real sampler (Sampler Points, two at a time,
  interpolated round the ring) instead of holding the picture for 0.5 s.
- Help texts say which settings also apply in Game Mode.

### Removed
- The *Profiles* page of the Settings app (values a profile once wrote stay as they are).

## [1.2.4] - 2026-12-21

### Added
- *Edge Depth* on the Picture page (`bandFrac`, 3-30 %, default 8 %): how far into the picture each
  LED measures, for HDMI and streaming. Changes apply at once; the zone layouts are rebuilt.

## [1.2.3] - 2026-12-21

### Added
- "Restart Service" on the General page of the settings app: the service stops, the app starts it
  again, and it reads every setting fresh. Changing the WLED IP address does this by itself.

### Fixed
- The test pattern list (and any long choice list) had more entries than its dark panel; the panel
  now grows with the list.
- A WLED address (or any setting) saved while the service was still starting was never applied
  until the TV was restarted: the service took its "already seen" mark of settings.json only after
  its startup checks, so a change made in between counted as already applied. It now re-reads the
  settings once when its settings watch starts.
- A changed WLED IP address is shown as taken right away. Before, the status kept the old address's
  send error ("Cannot reach WLED: Permission denied") while the settings app was open, because with
  no video in front no frame was sent that could clear it. The status now names the address in use
  and says "Applying the new WLED address" until the service has taken it.
- Updating from a self-built package (own `config.json` with WLED address and LED layout) to the
  release build from Apps2Samsung no longer loses those values: the service moves them into
  `settings.json` before it replaces `defaults.json`.

## [1.2.2] - 2026-12-21

### Added
- Streaming (DRM apps) has its own colour values: **Streaming Colour** (`ppiSaturation`) and
  **Streaming Colour Blend** (`ppiSpatial`). Until now Colour did not reach the streaming path at all,
  and Colour Blend was shared with the picture path although the sampler has far fewer points.
  Profiles set both.
- Test pattern *All Main Colours* (red, orange, yellow, green, cyan, blue, magenta, white, 2 s each).

### Changed
- Settings app: every setting that applies to only one path says so (HDMI/PS5 or streaming), and the
  Streaming page and *Sampler Points* state that they have no effect on HDMI or the PS5.

## [1.2.1] - 2026-12-21

### Fixed
- The Settings app showed the old build id `v8` as version; the app version now follows the package
  version (`v1.2.1`), and CI checks that both stay equal.

## [1.2.0] - 2026-12-21 (TizenAmbilightZen)

### Changed (TizenAmbilightZen)
- **Breaking:** own package ids `dev.ninjaduck90.TizenAmbilightZen` (service) and
  `dev.ninjaduck90.TizenAmbilightZenSettings` (Settings app), app names *TizenAmbilightZen* and
  *TizenAmbilightZen Settings*. Uninstall the original TizenAmbilight and Ambilight Settings first.

### Added (TizenAmbilightZen)
- Setup assistant on the Settings app's first start while no WLED address is set: IP, LED count,
  LEDs per side, start, direction and Streaming preset, then the edge colour test.
- Import of the original TizenAmbilight's settings (first start, or *Support → Import from TizenAmbilight*).
- Calm streaming mode for the hardware sampler (DRM apps): `ppiAlpha`, `ppiAlphaCut`, `ppiCutAlpha`,
  `ppiPunch`, `ppiDespike` (median of three), `ppiDeadband`, with a *Streaming* page in the Settings app.
- Presets: `ppiPreset`, `videoPreset`, `colourPreset`; per-zone floating-point glide (`videoGlide`,
  `ppiGlide`, `videoCalm`, `videoCut`).
- Colour correction for green-heavy strips: `whiteG` and `yellowFix`.
- Settings app: smoothing test page with moving test patterns.

### Added (build v8)
- **Ambilight Settings**, an on-TV settings app (separate package `dev.ritwickverma.AmbilightSettings`,
  its own TPK), styled after the TV's own
  settings menu. It sets the WLED IP address and port, LED count, LEDs per edge, start position,
  direction, brightness, colour, smoothing, black bars, update rate, picture source and sampler
  points, and has an edge colour test and a reset. Every change is saved to `settings.json` in the
  service package's `shared/trusted` directory and kept across restarts and updates.
- The service applies `settings.json` live within about a second, without a restart. Values set
  there take precedence over `config.json`.
- `ledsTop` / `ledsRight` / `ledsBottom` / `ledsLeft`: explicit LEDs per screen edge.
- Telemetry: `user_settings_source`, `edge_counts`, `settings_app` (heartbeat state).
- Startup failures are reported: a `booting` telemetry phase every 10 s until the main loop starts, a
  `startup_failed` report with the stage and log, and `service-error.txt`, shown in the Settings app.

### Added (build v7)
- S95B/Tizen 6.5 support through the legacy `cs_ve_*` hardware colour sampler, selected
  with `captureBackend: "ppi"`. Known RGB, white and black video was verified from native
  measurements through WLED live pixel output on `QE55S95BATXXN`, using a partner-signed
  `tizen90` build without retargeting. Full-frame capture, DRM and HDMI remain unverified
  on this model.
- Complete-family discovery for `cs_ve_*`, `ve_*` and `ppi_ve_*`, condition validation,
  sampler-family/export telemetry and host regression tests.
- Runtime platform version and pointer-size telemetry; native loader errors include `dlerror`.

### Fixed
- Forced sampler startup no longer depends on the video-plane library. Missing capture
  libraries no longer prevent live control and telemetry from starting.
- Reject the ARM32-only video-plane ABI in a 64-bit process before writing native pointers.
- Docs: signing needs a **partner**-level certificate. A public certificate installs and starts the app,
  but Tizen blocks the capture libraries (`Operation not permitted`). Reported in #1; the docs
  previously said public was enough.
- Compatibility table: 2021 / Tizen 6.0 report (#2).
- README: TizenAmbilight is now listed in the Apps2Samsung community catalog; install steps
  updated (was "catalog entry pending").

## [1.0.0] — 2026-10-22 (build v6)

### Added (v6)
- **DRM fallback.** When the video plane returns `rc=-4` (copy protection) three times in a row, the app
  switches to the TV's own RGB-measure block (`libvideoenhance` `ppi_ve_*`, the interface Samsung's Hue
  Sync support uses) and hands back to the plane on the first `rc=0`. It reads spot colours, never a frame
  of protected video. Measured limits on the one tested TV (S84F, Tizen 9): 2 measure slots, about
  100-116 readings per second, per-spot refresh 12-15 Hz at 8 spots, 8-10 Hz at 12, 4-5 Hz at 24
  (default), about 1.4 Hz at 73 (measured at a 17 ms settle; the shipped default is the TV-reported 20 ms,
  which measured 80-99 readings/s and 3.3-4.1 Hz per spot at 24 spots). The ~25 fps the strip is rendered at is interpolation between those
  updates, not new measurements. Letterbox bars are detected and cropped (`ppibars`). Hand-back to the
  plane is implemented and was seen to trigger once on a pre-release build (a static-scene `rc=0` while a
  streaming app was on screen); the real end of protected playback has **not** been observed; colour fidelity against the plane is
  **unmeasured**. See `docs/how-it-works.md#drm-fallback`.
- Settings `ppiZones` (default 24) and `ppiSettleMs` (default: the TV-reported value); `ppiZones` is also an
  optional field in the Apps2Samsung catalog entry. Control tokens `backend=2`, `pz`, `psleep`, `ppibars`
  and the read-only diagnostics `ppigrid`, `pfresh`. Telemetry gains `backend_active`, `ppi_*` counters and
  a `ppi` block.
- README: an Install section that says plainly why no pre-signed `.tpk` exists (the signing certificate
  embeds one TV's DUID), a Compatibility section (tested on the S84F / Tizen 9 only, what the TV must
  provide, how to check from the log and telemetry) and a "DRM content" section.

### Changed (v6)
- The fallback's slot count and settle time come from `ppi_ve_get_rgb_measure_condition` (clamped), never
  from constants measured on one TV. If `libvideoenhance.so` or a symbol is missing, or the condition is
  implausible, the app stays on the plane, logs why, and makes no further `ppi_ve` call.
- A config with no `wledIp` now reports `IDLE: no wledIp configured` in telemetry (it previously claimed
  datagrams were being sent).
- The release workflow's artifact is named `...-default-cert.tpk` and its notes say it is a default-signed
  build for re-signing, not an installable package.

## v5 (MR !3)

### Added
- `config.json` settings file, bundled into the TPK (`res/config.json`). Copy
  `config.example.json`, edit it, and build. Precedence: app preference > `config.json` > default.
- Apps2Samsung catalog entry (`packaging/apps2samsung/`). Its install form fills in the WLED IP, LED
  count and strip mapping, so no build is needed.
- `peak` is now a settings key (it was token-only), and there is a new `barRows` / `brows` switch for
  letterbox row detection.
- CI on GitLab and GitHub. Tagged releases publish the TPK plus `SHA256SUMS` as a GitHub Release.
- Host tests for zone→LED mapping, the config parser and power-state parsing (79 checks).
- Documentation: a new README, `docs/` (how it works, configuration, development), CONTRIBUTING,
  issue templates.

### Changed
- **Breaking:** the package id is now `dev.ritwickverma.TizenAmbilight` (was
  `io.gh.hermes.TizenAmbilight`). Uninstall the old app first.
- **Breaking:** no built-in WLED, telemetry or control addresses. A fresh install sends nothing until
  `wledIp` is set, and empty endpoints are skipped quietly instead of erroring.
- `ledCount` and `zoneCount` default to each other, and both are capped at 490 (the DRGB limit; was 512).
  `mapOffset` now defaults to 0.
- Letterbox **row** detection is off by default. Pillarbox column detection stays on.
- `Program.cs` is split into focused partial-class files. There is no logic change from the split.

### Fixed
- Startup required the *legacy* capture library even when the default video-plane backend was
  selected and ready. On firmware without `libdisplay-capture-api` the app would have idled forever.
- `ConfigFile.Load` now resets earlier values (found by the new tests).

## v4 — 2026-10

First public source release: video-plane capture, HDR/gamut colour pipeline, adaptive tone curve,
WLED DRGB output, control channel and telemetry. Verified on a 2025 Samsung S84F (Tizen 9).
