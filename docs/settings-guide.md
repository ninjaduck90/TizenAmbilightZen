# TizenAmbilightZen settings guide

Everything here is set on the TV in **TizenAmbilightZen Settings**. Values are saved at once, survive
updates and apply to the LED strip within about a second. The key in `code` is the name used in
`config.json` (see [configuration.md](configuration.md) for the original keys).

**Two capture paths.** Most of the settings belong to one of two ways the app sees the picture:

* **Picture path** (YouTube, Jellyfin, live TV, HDMI outside Game Mode): the whole video picture,
  about 25 times a second.
* **Sampler path** (Netflix, Disney+, Prime Video and other protected apps, and on some TVs, such as the
  S90H, consoles in **Game Mode**): the TV hides the picture, so the app reads the TV's built-in colour
  sampler, a few small spots round the screen that update much more slowly.

## Pages

| Page | What is on it |
|---|---|
| **Ambilight** | on/off, status, picture source, Restart Service, Last Stop |
| **LED Strip** | WLED address, LED count, LEDs per edge, start position, direction, Edge Colour Test |
| **Colours** | Colour Style, Yellow Correction, White Balance; advanced: brightness curve, Colour, Colour Blend, Black Level for both paths |
| **HDMI / PS5** | Style, Colour Areas, Edge Depth, black bars, HDR, Dim Paused Picture, Light Off on Still Picture; advanced: the single motion values |
| **Streaming** | Style, Colour Areas, Light in App Menus, Detect Black Bars, Dark Detail, Measure Wait and its test; advanced: Focus on Motion, Sampler Points and the single motion values |
| **Tests** | moving test patterns on the strip |
| **Web Panel** | the settings in the browser: on/off, PIN, address |
| **Home Assistant** | the local API: on/off, address, token |
| **MQTT** | every setting in Home Assistant: on/off, connection, broker address, user, password |
| **More** | import from the original app, reset, version |

Each page with details has **Show Advanced Settings**. A **Style** other than *Custom* sets the
motion values for you, and a **Colour Style** the colour values. Those rows are then greyed out and say which
setting is in charge, for example *Set by Colour Style: Natural*; choose *Custom* there to set them yourself.
All keys are unchanged from 1.2.x, so stored values keep working after an update. The old *Profiles* page is gone; values a profile once wrote
stay as they are.

## Ambilight page

**Ambilight** (`outputEnabled`) switches the light, **Restart Service** starts the service again. **Last Stop** shows when the service last ended without being asked to. **Picture Source**
(`captureBackend`): *Video (recommended)* reads the picture and changes to the hardware sampler by itself for protected
apps. *Hardware Sampler* uses only the measuring points, for older TVs where Video stays dark.

## HDMI / PS5 page

**Style** (`videoPreset`) on the picture path:

| Style | Response Speed | Scene change speed | Scene Cut Threshold | Still Picture Calm |
|---|---|---|---|---|
| Calm | 0.12 | 0.25 | 70 | 5 |
| Balanced | 0.18 | 0.35 | 55 | 4 |
| Lively | 0.30 | 0.50 | 40 | 3 |
| Responsive | 0.45 | 0.65 | 30 | 2 |
| Custom (default) | Response Speed (`alpha`), Scene Cut Threshold (`videoCut`), Still Picture Calm (`videoCalm`) |

**Game Mode.** On TVs that hide the picture in Game Mode (seen on the S90H with a PS5, with or without
HDCP), the console runs on the sampler path. The app detects this from a flag the TV sets on every
reading, and then:

* uses the HDMI / PS5 **Style** with the sampler's motion values (the same four styles as Streaming;
  *Custom* uses the streaming values);
* measures 10 points with Focus on Motion always on;
* waits per reading as set by **Game Mode Measure Wait** (below): the TV needs about twice as long
  as for films;
* holds a single point that jumps alone and measures it again in the next batch, so one-reading flashes
  never reach the strip;
* forgets black bars from the previous source.

Limits: the strip is built from a few small spots, not the whole edge, so it is slower than HDMI
outside Game Mode and can miss small details. The console's own menus cannot be told apart from a game.

**Colour Areas** (`colourAreas`): *Detailed* gives every area its own colour. *Grouped* lights
neighbouring areas with similar colours as one block. *Dominant* cuts the strip into blocks of about five
areas, each showing its strongest colour. In Game Mode on the sampler, Dominant works like Grouped.

**Edge Depth** (`bandFrac`, 3-30 %, default 8 %): how far into the picture each LED measures. 8 %
follows the very edge; 12-15 % averages more of the picture. On the sampler path it moves the spots
further in.

**Game Mode Measure Wait** (`ppiGameSettleMs`, 10-60 ms, 0 = *Auto*): how long the sampler waits per
reading in Game Mode. *Auto* uses the value measured for your TV model (S90H: 34 ms with no early
reads, measured with a 60 Hz test video and in a 120 Hz PS5 game, about 57 readings a second) and the
safe 40 ms on every other TV (about 49 a second), and adds 1-2 ms if early reads show up while you play.
Other TVs may need other values. Too low gives flicker or wrong colours: then set it higher. Background:
[findings](findings-s90h.md#measure-wait-game-mode).

Other settings: **Ignore Black Bars** (`bars`), **HDR Picture** (`hdr`), **Dim Paused Picture**
(`staleMs`), **Update Rate** (`targetFps`).

**Light Off on Still Picture** (`stillOffMs`, 0-60 min, default 2, 0 = *Off*): the LEDs fade out when the whole picture
has not moved for this long, and come back when it moves. Samsung OLED TVs start their screensaver after two
minutes of a still picture, but the video plane keeps delivering the paused picture underneath. If you close the screensaver
and stay on pause, the light stays off until the film goes on. Works for HDMI and for paused streaming apps, not
while the hardware sampler measures (consoles in Game Mode).

## Streaming page (protected apps)

**Style** (`ppiPreset`):

| Style | Smoothness | Scene Cut Threshold | Scene Change Speed | Still Picture Calm | Glitch filter |
|---|---|---|---|---|---|
| Calm | 0.07 | 70 | 0.15 | 6 | on |
| Balanced (default) | 0.09 | 55 | 0.22 | 5 | on |
| Lively | 0.12 | 45 | 0.30 | 3 | on |
| Responsive | 0.16 | 35 | 0.45 | 2 | off |

All styles turn the scene-cut flash off. With **Custom**:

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

Streaming measurement (not part of the Style):

* **Colour Areas** (`ppiColourAreas`): *Detailed* or *Grouped* (see the HDMI / PS5 page).
* **Light in App Menus** (`ppiNotReadyFallback`, default off): off, the light fades out about 1.5 s
  after you leave a film for the app's menu (browse pages, previews); films and paused films keep their
  light. On, menus stay lit.
* **Detect Black Bars** (`ppiBars`, default on): finds fixed bars of wide films and moves the spots
  onto the picture. A bar must be near-black (HDR bars read 0-13 of 1023) and confirmed several times.
  Bars are forgotten when another app takes over.
* **Dark Detail** (`ppiDarkDetail`, default off): in dark areas each point also measures two spots
  beside it and shows the average, so faint lights glow steadily. Dark areas react about half a second
  slower. Also applies in Game Mode on the sampler.
* **Measure Wait** (`ppiSettleMs`, 0 = *Auto*): how long the sampler waits before reading a spot. Auto
  starts at the TV's own value (usually 20 ms). On a paused picture it tests how short this TV can go
  and uses that. A suspicious reading is read again at the full wait, and early ones are dropped. Later
  checks add 1 ms on early reads, 2 ms when in doubt, and never lower it. *Test Measure Wait* runs the
  test on a black and white test picture (about 15 s); it only sets the streaming value and does not run
  while the TV reports Game Mode. Game Mode has its own *Game Mode Measure Wait* on the HDMI / PS5 page. Background and measurements: [findings](findings-s90h.md).
* **Focus on Motion** (`ppiFocusMotion`, advanced, default off): one of the TV's two slots goes to the
  spot that changes most, so moving edges are re-measured several times as often. Calm spots are read
  half as often.
* **Sampler Points** (`ppiZones`, advanced): spots round the screen. Fewer means each is measured more
  often, but the result is coarser. Streaming only: Game Mode (PS5) always uses its own fixed 10 points.

Streaming colour (on the *Colours* page under advanced; not part of the Style or the Colour Style):

* **Streaming Colour** (`ppiSaturation`, 0-2, default 1.00): colour intensity of the measured points.
  Up to about 1.40 for a more vivid look. Before 1.2.2 streaming had no colour setting at all.
* **Streaming Colour Blend** (`ppiSpatial`, 0-1, default 0.50): mixes neighbouring points into one
  soft halo. With 12-16 Sampler Points, 0.50-0.60 hides the steps between them.

## Colours page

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

Tune both with the *White / Yellow / Orange* test pattern on the Tests page. On the author's
68-LED COB strip `whiteG 0.90` and `yellowFix 0.30` give a clean yellow.

## Tests page

Test patterns on the strip that keep running on every page until set to **Off**, so you can change
values and watch the effect:

* **Chaser** (Picture/PS5 or Streaming timing): a dot circles the TV; good smoothing pulls a soft tail.
* **Colour Change + Noise**: a new colour every 3 s with noise in between; the light should stay calm.
* **Chaser, unsmoothed**: the raw pattern for comparison.

The *Streaming* variants measure the moving pattern the way the TV's sampler does: your Sampler Points
spread round the ring, two at a time, one pair per settle time (about 100 readings a second), with
linear interpolation between neighbouring points. With 12 points each point is re-measured about
every 120 ms.
* **White / Yellow / Orange**: for white balance and yellow correction.
* **All Main Colours**: red, orange, yellow, green, cyan, blue, magenta and white, 2 s each, to check
  that the colour correction leaves the other colours alone.

## LED Strip page

WLED IP address, port and LED count; LEDs per edge, **Start Position** and **Direction**. The **Edge
Colour Test** lights the top red, right green, bottom blue and left yellow to check the layout.

**Search for WLED** lists the controllers in your network; OK takes one over. If yours is missing, check that it is
switched on, or type its address under *WLED IP Address*. A strip in another network (an IoT network, for example) shows up
when the router passes mDNS on.

If the WLED gets a new address later, the app finds the same controller again, usually within two minutes. While it is
looking, *Status* on the Ambilight page says so. It never switches to a different WLED, unless that one sits at the
stored address and the old one is gone.

## Web Panel page

Opens these settings in the browser of a phone or PC in the same network. Changes apply at once; both
sides show what the other one changed. Turn **Web
Panel** on, open the **Address** shown there and enter the **PIN**. The first switch-on makes a random
PIN; you can choose your own. A new PIN logs every browser out. After five wrong PINs the login is
locked for a minute, then longer. The page works while the service runs. On the S90H it also opened with the TV switched off (standby);
other TVs may cut the network then.

A few things stay on the TV: the PIN, *Restart Service*, *Test Measure Wait* (it needs a picture on the
screen) and the import from the original app. A test pattern started in the browser ends a few seconds
after the page is closed or the phone is locked. *Reset Settings* in the browser keeps the panel and its
PIN; on the TV it turns the panel off.

Off (the default) nothing runs and no port is open. Never forward the port to the internet.

## Setup assistant and import

On the first start without a WLED address the Settings app walks through IP, LED count, LEDs per edge,
start, direction and streaming Style, then turns on the Edge Colour Test. If the original
TizenAmbilight is still installed and signed with the same certificate, it offers to import its
settings instead (also under *More → Import from TizenAmbilight*). *More → Reset Settings*
returns to the installed defaults.

## Home Assistant page

**Local API** lets Home Assistant or a script in the same network switch and pause the light and read its status.
The first switch-on makes a random **Token**; **New Token** replaces it. Set-up, ready-made configuration and all
commands: [Home Assistant guide](home-assistant.md).

## MQTT page

**MQTT** connects to the broker in your home network; the TV then appears in Home Assistant with a control for every
light setting. **Connection** shows whether it works, and if not, why. User name and password are typed with the TV's on-screen keyboard or, easier, in the Web Panel.
Off (the default) there is no connection. Set-up and topics: [MQTT guide](mqtt.md).
