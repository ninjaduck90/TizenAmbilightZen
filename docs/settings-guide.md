# TizenAmbilightZen settings guide

Everything here is set on the TV in **TizenAmbilightZen Settings**. Values are saved at once, survive
updates and apply to the LED strip within about a second. The key in `code` is the name used in
`config.json` (see [configuration.md](configuration.md) for the original keys).

**Two capture paths.** Most of the settings belong to one of two ways the app sees the picture:

* **Picture path** (YouTube, Jellyfin, games, live TV, HDMI): the whole video picture, about 25 times
  a second.
* **Streaming path** (Netflix, Disney+, Prime Video and other DRM apps): the TV hides the picture, so
  the app reads the TV's built-in colour sampler, a few spots round the screen that update slowly.

Which settings belong to which path:

| Applies to | Settings |
|---|---|
| **Picture path only** (HDMI, PS5) | Video Preset, Response Speed, Still Picture Calm, Scene Cut Threshold, Colour Style, Colour, Colour Blend, HDR Picture, Ignore Black Bars |
| **Streaming path only** (DRM apps) | everything on the *Streaming* page, incl. Streaming Colour and Streaming Colour Blend, and *Support → Sampler Points* |
| **Both paths** | Edge Depth, Auto Brightness, Gamma, Black Level, White Balance, Yellow Correction, Update Rate, LED Strip and Layout |

The picture path always uses one zone per LED, so **Sampler Points** has no effect on it.

## How the pieces fit together

| Layer | What it sets | Where |
|---|---|---|
| **Profiles** | everything at once (streaming, picture and colour) | *Profiles* page |
| **Streaming Preset** | smoothing of the streaming path | *Streaming* page |
| **Video Preset** | smoothing of the picture path | *Picture* page |
| **Colour Style** | how colourful and separated the LEDs look | *Picture* page |
| **Colour correction** | white balance and yellow correction of your strip | *Picture* page |

A **preset** overrides the single values it controls; those rows are greyed out while it is active.
Choose **Custom** to set them by hand. A **profile** is a one-shot loader: it writes a complete set of
values (and sets the presets to Custom), after which you can fine-tune anything.

## Profiles

| Profile | Character | Streaming points | Streaming smoothing | Colour blend (Picture / Streaming) | Colour (Picture / Streaming) |
|---|---|---|---|---|---|
| Original (unchanged) | behaves like the unmodified app: original smoothing, no glitch filter, no still-picture calm, flash on cuts | 24 | 0.25 | 0.50 / 0.50 | natural / 1.00 |
| Calm | very calm, soft colours | 12 | 0.07 | 0.50 / 0.60 | 1.10 / 1.10 |
| Balanced | calm with stronger colours | 16 | 0.09 | 0.35 / 0.50 | 1.30 / 1.30 |
| Lively, calmed | reacts like Lively but without jitter | 16 | 0.12 | 0.35 / 0.45 | 1.40 / 1.40 |
| Lively | fast and detailed | 20 | 0.12 | 0.20 / 0.35 | 1.40 / 1.40 |
| Vivid | very strong, separate colours, calm movement | 20 | 0.12 | 0.15 / 0.30 | 1.70 / 1.60 |
| Maximal | as fast and colourful as possible, short effects too, no glitch filter | 24 | 0.16 | 0.10 / 0.25 | 1.70 / 1.60 |

Streaming gets more blend than the picture path because it has only 12-24 measuring points instead
of one zone per LED.

Fewer streaming points means each point is measured more often (faster, but coarser).

## Streaming page (DRM apps)

**Streaming Preset** (`ppiPreset`):

| Preset | Smoothness | Scene Cut Threshold | Scene Change Speed | Still Picture Calm | Glitch filter |
|---|---|---|---|---|---|
| Calm | 0.07 | 70 | 0.15 | 6 | on |
| Balanced (default) | 0.09 | 55 | 0.22 | 5 | on |
| Lively | 0.12 | 45 | 0.30 | 3 | on |
| Responsive | 0.16 | 35 | 0.45 | 2 | off |

All presets turn the scene-cut flash off. With **Custom**:

* **Streaming Smoothness** (`ppiAlpha`, 0.02-1): how quickly the LEDs follow small changes. Lower is
  calmer; 0.12 glides over about a third of a second.
* **Ignore Single Glitches** (`ppiDespike`): uses the middle of the last three readings per spot, so one
  wrong reading never reaches the strip. Costs one reading of delay.
* **Still Picture Calm** (`ppiDeadband`, 0-40): changes up to this size are ignored, so measurement
  noise on a still picture does not flicker. 3-6 is enough.
* **Flash on Scene Cuts** (`ppiPunch`): short brightness boost on hard cuts. Off keeps streaming calm.
* **Scene Change Speed** (`ppiCutAlpha`): how fast a zone glides into a new scene.
* **Scene Cut Threshold** (`ppiAlphaCut`, 0-200): how much one spot must change to count as a scene
  change and use Scene Change Speed. 200 means never.

Every zone glides on its own and in floating point (`ppiGlide`), so a change along one edge does not
move the whole strip and slow fades do not step.

Streaming colour (not part of the Streaming Preset, and not touched by Colour Style):

* **Streaming Colour** (`ppiSaturation`, 0-2, default 1.00): colour intensity of the measured points.
  Up to about 1.40 for a more vivid look. Before 1.2.2 streaming had no colour setting at all.
* **Streaming Colour Blend** (`ppiSpatial`, 0-1, default 0.50): mixes neighbouring points into one
  soft halo. With 12-16 Sampler Points, 0.50-0.60 hides the steps between them.

## Picture page

Everything here except Auto Brightness, Gamma, Black Level, colour correction and Update Rate applies to the picture path (HDMI, PS5) only.

**Video Preset** (`videoPreset`) for the picture path:

| Preset | Response Speed | Scene change speed | Scene Cut Threshold | Still Picture Calm | Flash |
|---|---|---|---|---|---|
| Film | 0.12 | 0.25 | 70 | 5 | off |
| Standard | 0.18 | 0.35 | 55 | 4 | off |
| Gaming | 0.30 | 0.50 | 40 | 3 | unchanged |
| Custom (default) | Response Speed (`alpha`), Scene Cut Threshold (`videoCut`) and Still Picture Calm (`videoCalm`) below |

**Colour Style** (`colourPreset`):

| Style | Colour Blend | Colour | Brightness curve | Black Level |
|---|---|---|---|---|
| Natural (the original look) | 0.50 | 1.00 | Auto Brightness | 12 |
| Vivid | 0.20 | 1.40 | gamma 1.3 | 8 |
| Intense | 0.10 | 1.70 | gamma 1.2 | 6 |
| Custom (default) | the single values below |

* **Colour Blend** (`spatial`): mixes neighbouring zones into one soft halo; lower keeps colours apart.
* **Colour** (`saturation`): 1.00 matches the picture, higher is more vivid.
* **Auto Brightness** (`adaptiveGamma`) / **Gamma** (`gamma`): brightness curve; auto follows the scene.
* **Black Level** (`black`): values below it stay off.

**Colour correction** for your strip (applies to every path, preset and profile):

* **White Balance Red / Green / Blue** (`whiteR`, `whiteG`, `whiteB`, 0.30-1.50): brightness of each LED
  channel. Many strips have a strong green chip: if white looks green, lower green (about 0.85-0.95).
* **Yellow Correction** (`yellowFix`, 0-0.70): takes green back in yellow and orange only, leaving pure
  green, red, blue and white alone. Typical 0.20-0.40.

Tune both with the *White / Yellow / Orange* test pattern on the Smoothing Test page. On the author's
68-LED COB strip `whiteG 0.90` and `yellowFix 0.30` give a clean yellow.

**Edge Depth** (`bandFrac`, 3-30 %, default 8 %): how far into the picture each LED measures. 8 % follows
the very edge; 12-15 % averages more of the picture, so a thin dark frame or a dark border matters less.
Applies to both paths and takes effect at once.

Other picture settings: **HDR Picture** (`hdr`), **Dim Paused Picture** (`staleMs`), **Ignore Black
Bars** (`bars`), **Update Rate** (`targetFps`).

## Smoothing Test page

Test patterns on the strip that keep running on every page until set to **Off**, so you can change
values and watch the effect:

* **Chaser** (Picture/PS5 or Streaming timing): a dot circles the TV; good smoothing pulls a soft tail.
* **Colour Change + Noise**: a new colour every 3 s with noise in between; the light should stay calm.
* **Chaser, unsmoothed**: the raw pattern for comparison.
* **White / Yellow / Orange**: for white balance and yellow correction.
* **All Main Colours**: red, orange, yellow, green, cyan, blue, magenta and white, 2 s each, to check
  that the colour correction leaves the other colours alone.

## LED Strip and LED Layout pages

WLED IP address, port and LED count; LEDs per edge, **Start Position** and **Direction**. The **Edge
Colour Test** lights the top red, right green, bottom blue and left yellow to check the layout.

## Setup assistant and import

On the first start without a WLED address the Settings app walks through IP, LED count, LEDs per edge,
start, direction and Streaming Preset, then turns on the Edge Colour Test. If the original
TizenAmbilight is still installed and signed with the same certificate, it offers to import its
settings instead (also under *Support → Import from TizenAmbilight*). *Support → Reset Settings*
returns to the installed defaults.
