# How it works

This is the engineering write-up behind TizenAmbilight: which capture path it uses and why, how the
colours are computed, and the safety mechanisms around the strip. For setup, see the
[README](../README.md).

```
video plane (960x540 NV12, in memory)
  -> N perimeter zones, per-zone YUV average        (subsampled x3)
  -> colour matrix once per zone                    (BT.2020, PQ code domain when hdr=1)
  -> gamut map BT.2020 -> BT.709                    (soft: desaturate toward luminance)
  -> saturation -> adaptive EMA -> perimeter ring blur -> stale fade
  -> tone map (black-level crush + scene-adaptive gamma)
  -> WLED DRGB over UDP :21324
```

That is the full-frame S84F path. The S95B uses a separate primary source:

```
video processor (libvideoenhance, cs_ve_* on Tizen 6.5)
  -> TV-reported RGB-measure slots -> rolling perimeter spots (12 in S95B validation)
  -> 10-bit RGB reduced to 8-bit -> interpolate over N perimeter zones
  -> shared smoothing, tone map and WLED DRGB output
```

The sampler never receives a frame and does not apply the plane's PQ decode or gamut conversion.
The default remains `video_plane`; S95B installations select `captureBackend: "ppi"` explicitly.
See [S95B setup](../README.md#s95b-setup-build-v7).

## Contents

- [Why the video plane](#why-the-video-plane)
- [Colour handling](#colour-handling)
- [Zones, sampling and mapping](#zones-sampling-and-mapping)
- [DRM fallback](#drm-fallback)
- [S95B compatibility and API discovery](#s95b-compatibility-and-api-discovery)
- [Output](#output)
- [Liveness, standby and safety](#liveness-standby-and-safety)
- [Settings app](#settings-app)
- [How this differs from other Tizen ambilights](#how-this-differs-from-other-tizen-ambilights)

---

## Why the video plane

The obvious path is Samsung's `dc_request_capture_to_file_sync`. It works and captures real PNGs, but
it returns the **screen/UI layer**. That layer goes static during playback, so an ambilight built on it
goes dark the moment a film starts. It is kept as a non-default fallback backend.

The plane that follows a playing film is the video plane. It is reachable through
`secvideo_api_capture_video_main(w, h, param)` in `libvideo-capture.so.0.1.0`, which fills
**caller-owned buffers** with a Y plane plus interleaved chroma (NV12) at 960×540 and returns `0` on
success. There is no file, no encoder and no decoder anywhere on the path.

Both entry points are reached through `dlopen`/`dlsym` (`libdl.so.2`). That means no link-time
dependency on Samsung libraries and no NuGet packages, and **no `/dev` node is ever opened**.

### Return codes

| rc | meaning |
|---|---|
| `0` | success |
| `-1` | "not ready". Clears by itself; a short burst right after app start is normal. |
| `-2` | scaler failure. The capture subsystem is wedged until the TV is power-cycled (see [Updating safely](../README.md#updating-safely)). |
| `-4` | DRM-protected content (`SEC_VIDEO_ERR_COPY_PROTECTION`). The plane is withheld. After three in a row the app switches to the TV's colour-measurement fallback, see [DRM fallback](#drm-fallback). Without that API available, the strip goes dark. |

### The capture parameter struct

The `secvideo_capture_param` layout was taken from Samsung's own decompiled
`Tizen.TV.System.ContentAnalysis.dll`. It was then confirmed on the device by reading back the fields
the library fills in (`ret_y_pitch = 960`, `ret_c_pitch = 960`, `ret_interlaced = 0`):

| off | type | field |
|---|---|---|
| +0x00 | u32 | `uYSize` |
| +0x04 | u32 | `uCSize` |
| +0x08 | int | `ret_width` (out) |
| +0x0c | int | `ret_height` (out) |
| +0x10 | ptr | `pYAddr` (our buffer) |
| +0x14 | ptr | `pCAddr` (our buffer) |
| +0x18 | int | `no_lock_no_copy` |
| +0x1c | u32 | `color_format` |
| +0x20 | u32 | `protected_on` |
| +0x24 | u32 | `capt_3dmod` |
| +0x28 | u32 | `ret_interlaced` (out) |
| +0x2c | u32 | `ret_y_pitch` (out) |
| +0x30 | u32 | `ret_c_pitch` (out) |

The chroma layout was settled on the S84F: NV12 interleaved, pitch 960, non-interlaced. This was
confirmed two independent ways: by autocorrelation of a dumped plane (period-2 byte alternation), and
by the library's own `ret_c_pitch`.

These are validated ARM32 offsets, not a cross-model ABI guarantee. Build v7 refuses this backend
in a 64-bit process before writing pointers. Full-frame capture has not been verified on the S95B.

### Legacy file backend (non-default)

`dc_request_capture_to_file_sync(_dc_capt_req_data*)` from `libdisplay-capture-api.so.0.0` takes a
296-byte request struct:

| off | type | field | value used |
|---|---|---|---|
| +0x00 | u32 | `app_type` (≤6) | 4 |
| +0x04 | u32 | `capture_mode` (≤4) | 0, **the working mode**; 1 and 2 return `rc=1` and write nothing |
| +0x08 | u32 | `compress_type` | 0 = PNG, 1 = JPEG |
| +0x0c | u32 | `jpeg_quality` | 90 |
| +0x10 | char* | `dir_path` (`access(W_OK)` checked) | the app's own data dir |
| +0x14 | char* | `file_name` | any |
| +0x18 | int | `width` (in/out) | requested; the library clamps it (floor 480×270) |
| +0x1c | int | `height` (in/out) | |
| +0x20 | int | `ret_width` (out) | |
| +0x24 | int | `ret_height` (out) | |
| +0x28 | char[256] | `ret_path` (out) | authoritative |

`rc == 0`, a non-empty `ret_path` and a file on disk together mean a usable frame. `rc == 1` with an
empty `ret_path` means there is nothing on screen (standby, or an unchanging UI); it does not mean the
API is broken. Malformed input returns a clean `-1`, so a bad struct cannot crash the TV.

The app decodes those files with its own first-party PNG decoder. A baseline JPEG decoder exists and
is tested, but it is not wired into the loop.

---

## Colour handling

The plane carries **PQ (SMPTE ST 2084) HDR** codes. Decoding them as SDR throws away the entire upper
half of the signal. The rest of the chain follows from that:

* **Matrix in the PQ code domain** (BT.2020 non-constant-luminance, full range), then **tone-map the
  luma** and scale R/G/B by that single factor. Applying the transfer **per channel** widens the gaps
  between channels and *invents* saturation. That was measured at +18% mean saturation, with a visible
  hue shift on exactly the most saturated zones.
* **Gamut.** HDR content uses BT.2020 primaries, while the LEDs are effectively BT.709/sRGB. Feeding
  2020 triples straight through renders them *less* saturated; converting them widened the measured
  chroma spread by 63%. Out-of-gamut colours are soft-mapped (desaturated toward their own luminance by
  the smallest amount that brings them back into gamut) rather than clamped, because clamping would
  crush a channel and distort the hue.
* **Adaptive gamma.** A single static curve cannot serve both a film whose picture sits at
  0.09–0.28 nits and bright game content. The tone curve is driven by the frame's **median** PQ code,
  not the mean, because a lamp or a specular highlight biases a mean badly. It is EMA-smoothed with a
  2 s time constant and quantised, so the lookup table is not rebuilt every frame.
* **Brightness belongs in `gamma`, not `gain`.** `gain > 1` multiplies the top of the range and clips
  it; `gamma` lifts the low and mid range and cannot clip.
* **`saturation`** scales chroma magnitude. That preserves hue and cannot create colour in a neutral
  zone. It is **not** a tint, and it does not repair a wrong transfer function.

Measured accuracy on coloured content: hue error 0.3–2.2°, and an output/input peak ratio of 0.97–1.00
per edge, once each zone's sampling box sits inside the painted band.

---

## Zones, sampling and mapping

Zones run clockwise from the frame's top-left corner, as seen from the front. With the default 73
zones:

```
top 23 (L->R)  ->  right 13 (T->B)  ->  bottom 24 (R->L)  ->  left 13 (B->T)
```

For any other zone count the same proportions are derived from the frame's edge lengths. Each zone
averages a **border band** 8% of the frame dimension thick, measured inward from the edge (77×43 px at
960×540). The image centre is never sampled.

Two details matter more than they look:

* **Every zone on the side edges keeps its own vertical segment.** If each zone instead samples the
  full active height, all the zones on an edge return the *same* colour by construction: 22 of 73 LEDs
  duplicate a neighbour, and it costs 3.7× more.
* **Subsampling stride** (`zoneSample`, default 3) steps through both axes. It cuts the work by 9× at
  1.4% mean error against an every-pixel reference. Zone extraction, not capture, is the frame-rate
  ceiling.

Mapping is **1:1**: zone *i* drives one LED, rotated by `mapOffset` and optionally reversed. LEDs
beyond the zone count are explicitly written `(0,0,0)` every frame. Spreading zones proportionally
across a longer strip accumulates drift and breaks the corner alignment. Unwritten LEDs keep showing
WLED's own segment output, which is why they must be written black rather than skipped.

### Black bars

Pillarbox (column) detection is on by default and finds real 4:3 content. Letterbox (row) detection is
off by default (`barRows`): on the reference TV, the library scales the content to fill the requested
box, so the plane carries no letterbox rows. The row test could only produce false positives there,
and it was observed cropping 25% of the picture. Adopting a crop needs `barHold` stable frames, and
giving it back needs six times as many, so a bright cut inside a letterboxed film does not make the
strip twitch.

---

## DRM fallback

When a streaming app plays protected video, `secvideo_api_capture_video_main` returns `rc=-4`
(Samsung's `SEC_VIDEO_ERR_COPY_PROTECTION`, named in the decompiled `Tizen.TV.System.ContentAnalysis`).
The plane is withheld. **TizenAmbilight does not try to get around that:** it never reads the
protected plane, never touches the secure path, and has no way to obtain a frame of protected video.

On the S84F it instead uses the same interface Samsung's own Hue Sync support uses,
`libvideoenhance.so` `ppi_ve_*`. That is the video processor's RGB-measure block: you give it a screen
position and it returns the mean 10-bit R, G, B of a small block there. It is the TV's own sanctioned
measurement, and what comes out is a colour, not an image.

```
ppi_ve_get_rgb_measure_condition   -> slot count, block size, settle time, measure-space size
ppi_ve_set_rgb_measure_position    -> point a slot at (x, y)
   ... wait the settle time ...
ppi_ve_get_rgb_measure_pixel       -> mean R, G, B of that block
```

Field results from a 2025 S90H (return codes per source, Game Mode, measured settle times, what did not
work) are in **[findings-s90h.md](findings-s90h.md)**.

### When it engages

* After **3 consecutive `rc=-4`** from the plane. On the S90H this includes consoles in Game Mode
  (with or without HDCP); the app then uses its Game Mode handling.
* With `ppiNotReadyFallback: 1`, also after a long `rc=-1` right after video frames (app menus on the
  S90H). With the default `0`, a long `rc=-1` while sampling turns the strip dark instead. `rc=-1` ("not ready") neither counts nor resets the
  streak, so the normal post-start burst cannot trigger it.
* Or independently with `captureBackend: "ppi"` or the control token `backend=2`
  (`backend=0` returns to the plane). Forced sampling does not probe the plane for hand-back.
* It needs `libvideoenhance.so` and all three symbols. If anything is missing or the TV reports an
  implausible condition, initialisation fails with a reason in the log and in telemetry
  (`ppi.init_error`). Automatic fallback stays on the plane; forced sampler mode reports failure
  without silently switching source. Initialization retries at most every 30 s while needed.
* While automatic fallback carries the strip, the plane is probed **twice a second**. The first `rc=0` hands the
  strip back. The hand-back was seen to trigger once on a pre-release
  build: in a static scene the plane answered `rc=0` while the streaming app was still visible, the
  strip returned to the plane, and about 20 s later the plane was `rc=-4` three times again and the
  fallback re-engaged. The case that matters, protected playback actually ending, has **not** been
  observed.

### Hard limits, as measured

Measured on the S84F with a streaming app playing protected video:

| quantity | value |
|---|---|
| measure slots the TV reports (`BlockCount`) | **2**. Addressing a higher index failed with `rc=-1`. The app never addresses a slot at or above the reported count. |
| fresh-read floor | 15-17 ms after arming a slot (about one 60 Hz frame); shorter waits return the previous position's colour |
| TV-reported settle time | 20 ms. The app waits exactly that unless you set `ppiSettleMs` / `psleep`. |
| total readings | **about 100 per second** at 20 ms, about **116 per second** at 17 ms |

Two slots at one reading per settle time is a hard ceiling. It is why the fallback measures a few spots
instead of the picture.

### Rolling sampler and what "fps" means here

One sampler thread owns the selected family's position/pixel calls. It walks `pz` positions spread evenly round the screen
edge (`ppiZones`, default 24), two at a time: arm both slots, wait, read both. The render loop never
waits for it. At the usual ~25 fps it takes the latest values, interpolates the `pz` measured zones
linearly round the ring onto all zones, and runs the normal smoothing, tone map and WLED path.

**The render rate is interpolation, not measurement.** The real rate is how often each *spot* is
refreshed, measured on the S84F at a 17 ms settle (at the default 20 ms settle, the final build
measured 80-99 readings/s, i.e. 3.3-4.1 Hz per spot at the default 24):

| `pz` (spots) | each spot refreshed |
|---|---|
| 8 | 12-15 Hz |
| 12 | 8-10 Hz |
| **24 (default)** | **4-5 Hz** |
| 73 (one per zone) | about 1.4 Hz |

More spots give a finer picture and a slower one. Fast motion on the screen is followed in steps of
roughly a fifth of a second at the default. The smoothing constants are rescaled to the real update
interval so the strip does not lag by seconds.

### Letterbox and pillarbox

The measure block sees the composed picture **including black bars**, which the video plane does not
(the library scales the plane to fill the request). Left alone, every top and bottom zone of a film would
sit in a bar. The sampler therefore probes the edges every 12 s: a bar is exact digital black (10-bit max
channel at most 6) spanning at least 6% of the height or width, a change must be seen on two probes in a
row, and a probe whose centre is also black is discarded. The zone layout is then mapped into the
picture rectangle. `ppibars=0` turns this off.

### What is not known

* **Colour accuracy against the plane is unmeasured.** Values are 10-bit shifted to 8-bit with no HDR
  decode. The strip follows the picture's colours, but it is not the same pipeline as the plane's.
* **Hand-back to the plane** on the S84F after protected playback really ends has not been observed
  (only the intermittent static-scene `rc=0` flip described above). On the S90H a paused film answers
  `rc=0` and hands back; see [findings](findings-s90h.md).
* Protected-playback behaviour on other TVs is unknown. The S95B's sampler was separately verified
  with non-protected native video, not with protected streaming. Slot count and settle time come from
  the selected family's condition response, not constants measured on the S84F.

### Diagnostics

Telemetry's `ppi` block reports `ready`, `init_error`, `cond_slots`, `cond_sleep_ms`, `samples_per_s_window`
and `per_zone_refresh_hz`, bar-probe results, and a six-point raw sample. Two read-only one-shot tokens
(they only read the slots the TV reported, and change nothing on the strip): `ppigrid=1` measures a
32x18 thumbnail of the picture (`grid_32x18_hex`), and `pfresh=1|2` runs a freshness test (does a slot
return the colour of the position it was just pointed at?) at several settle times and reports
`fresh_test`.

## S95B compatibility and API discovery

Build v7 also uses the hardware sampler as an independent primary backend on the 2022
`QE55S95BATXXN` running Tizen 6.5. The same `tizen90` build was installed with a Samsung partner
certificate and ran as a 32-bit process; no framework retargeting was needed on this device.

`RgbMeasureApi` discovers three exports together for each family:
`*_get_rgb_measure_condition`, `*_set_rgb_measure_position` and `*_get_rgb_measure_pixel`.
Partial families are reported but never combined. Preference order is:

| Runtime | Candidate order |
|---|---|
| Tizen below 7 | `cs_ve`, `ve`, `ppi_ve` |
| Tizen 7+, or unknown version | `ppi_ve`, `ve`, `cs_ve` |

Version only orders candidates. A family must have all three exports and a successful, plausible
condition response before position/pixel calls are allowed. The S95B exposed only `cs_ve_*`;
the S84F's `ppi_ve_*` preference remains unchanged. `ve_*` discovery is host-tested, not
verified on a third TV.

Condition validation requires 1-16 slots, positive dimensions no larger than 16384, and positive
block dimensions smaller than the measurement space. Invalid responses are recorded and the next
complete family is tried. Existing padded native buffers, slot guards and single-thread ownership
remain in place.

The S95B reported two slots, 16x16 blocks, 3840x2160 coordinates and 20 ms settle time. At 12
measured positions, steady operation reached about 99 readings/s, approximately 8 updates/s per
position; periodic bar probes reduce that temporarily. The spatial layout, interpolation and WLED
mapping are shared with the S84F, not a model-specific LED implementation.

With `captureBackend: "ppi"` (or live `backend=2`), no video-plane calls are made and neither
full-frame capture library is required for sampling. This is not automatic DRM fallback: it stays
on the sampler without polling the plane for hand-back. Missing plane/file initialization also no
longer prevents the control and telemetry workers from starting.

On-device validation used non-protected video through Samsung AVPlay. All five red/green/blue/
white/black checks passed against WLED's actual live pixel output, including all-zero LEDs for
black. A four-edge video also passed at logical LED midpoints. These tests establish colour response
and logical mapping, not calibrated colour fidelity or visually confirmed physical corner alignment.
Full-frame capture, HDR accuracy, protected streaming, HDMI, standby/wake and cold-boot autostart
remain unverified on this TV.

---

## Output

WLED realtime **DRGB** over UDP (default port 21324):

```
byte 0     0x02            DRGB
byte 1     timeout seconds
byte 2..   3 bytes/LED     R,G,B per LED
```

One datagram per frame, so each frame is atomic. DRGB caps a datagram at 490 LEDs, and the app caps
`ledCount` to match. Longer strips would need WLED's DNRGB protocol, which is not implemented.

**DRGB is last-packet-wins, so exactly one sender may own the strip.** Two senders produce visible
flicker between them. If you add another sender, have it pause this app through the control channel
while it streams.

All the blank-the-strip paths (no frame, standby, shutdown) go through one shared hold. It **re-sends**
the blackout at most once per second, with a 4 s timeout byte. A single blackout datagram expires, and
WLED then reverts to its own stored colour, which is how an ambilight ends up glowing orange at idle.

---

## Liveness, standby and safety

* **Power state is probed on the TV itself.** The app reads `http://127.0.0.1:8001/api/v2/`, which is
  reachable from inside a sideloaded app's sandbox, and caches the answer for 1 s. In standby the
  capture call is skipped entirely and the sampler is parked, because a blind loop hammers an API that is known to burst and then
  stop. The probe **fails toward trying**: if it cannot answer, the app assumes the panel is on and
  keeps capturing, so a broken probe can never make it treat an awake TV as off.
* **A stale frame is not a live frame.** A closed or paused video leaves its last decoded frame in the
  plane, so capture keeps succeeding while the picture is frozen. A cheap Y-plane signature detects
  that and fades the strip out. It ramps up fast and down slowly, so resuming never feels laggy.
* **Capture success is not evidence that the pipeline works.** Every safety mechanism reports its own
  counters in telemetry. Several of them exist because a silent failure was indistinguishable from a
  healthy run.
* **Firmware changes are loud.** The capture ABI is unversioned. The app records the platform version
  at every start and logs a warning when it changes, because an OS update can silently change the
  struct layout.
* **Crashes.** A per-frame try/catch and a global unhandled-exception handler black out the strip and
  flush the log instead of dying mid-packet. There is no auto-restart: `auto-restart` is off in the
  manifest.

---

## Settings app

The settings app is a separate package: a NUI UI app (`dev.ninjaduck90.TizenAmbilightZenSettings`, project
`TizenAmbilightZen.Settings/`) next to the headless service (`dev.ninjaduck90.TizenAmbilightZen`). Both
were first shipped in one TPK, but on the S95B (Tizen 6.5) updating a package that holds a service app
and a UI app leaves the service stuck in the .NET launcher: its `Main` never runs, and only installing
a single-app package recovers it. Two single-app packages update cleanly.

The two packages talk only through files in the service package's `shared/trusted` directory
(`apps_rw/dev.ninjaduck90.TizenAmbilightZen/shared/trusted/`). Tizen lets every package signed with the
same author certificate read and write it; Apps2Samsung signs both with the user's certificate. The
settings app finds the directory through `ApplicationManager` (`SharedTrustedPath` of the service).
They use no socket between them; the only listener is the one for the optional web panel and local API (`WebPanel.cs`, `WebApi.cs`, both off by default). On first start the service copies an older `settings.json` from
its `data/` directory there, so values saved by the single-package build are kept.

| file | written by | purpose |
|---|---|---|
| `settings.json` | settings app, on every change | the user layer above `config.json`; flat JSON, written atomically (temp file, flush, replace) |
| `ui-active` | settings app, every 2 s while open | heartbeat: `open`, or `test` while the edge colour test is on. Older than 6 s counts as closed, so a killed app cannot leave the test pattern on. |
| `status.json` | service, every 2 s, only while the heartbeat is fresh | state shown in the app (running, power, send rate, errors) |
| `defaults.json` | service, at startup when it changed | copy of the bundled `res/config.json`, which the settings package cannot read; the app shows these values for settings that are not in `settings.json` |
| `service-error.txt` | service, when startup fails | the exception and the startup stage; the app shows it as the service status. Deleted when the main loop starts. |

The service's I/O thread checks the modification time and size of `settings.json` once per second. On a
change, the main loop re-resolves the whole configuration and copies **only the fields that changed**
into the running config. A value set with a live control token therefore stays, unless the same
setting changes in the file. Zone-count and edge-count changes rebuild the zone layout (and the DRM
sampler's spot layout) on the next frame. While the heartbeat says `test`, the loop skips capture and
sends the edge colour test at 10 Hz, because the settings screen covers the picture anyway.

The status file is written only while the app is open, so the service does not wear the TV's flash in
normal use.

---

## How this differs from other Tizen ambilights

| | TizenAmbilight | [HyperTizen](https://github.com/reisxd/HyperTizen) | [TizenGlow](https://github.com/DuckieOnQuacks/TizenGlow) |
|---|---|---|---|
| What is read | full 960×540 video plane on S84F; hardware sample points on S95B or during fallback | a handful of sample points (`libvideoenhance`) | 6–14 sample points (`libvideoenhance`) |
| Output | WLED DRGB, direct | Hyperion / HyperHDR | WLED DDP or HyperHDR |
| HDR | PQ decode + BT.2020→709 on the plane only; sampler RGB has no HDR decode | n/a | not documented |
| UI | none (config file, optional control URL) | TizenBrew module | TizenBrew module, calibration screen |
| Tested on | S84F (Tizen 9, full frame + fallback); S95B (Tizen 6.5, sampler) | Tizen 6.5+ | Tizen 6.5+ |

Those projects document broader platform support. TizenAmbilight retains its full-picture path where
verified and can use the shared spot-sampling approach on the S95B.
