# Field findings: streaming and Game Mode on a Samsung S90H

What we learned while tuning the hardware-sampler path (`ppi_ve`) on one TV during December 2026. It
explains why the code does what it does, so the next person does not need to repeat the tests.

**Scope.** Unless stated otherwise, every number here was **measured on one Samsung S90H OLED (2025,
Tizen 10, 32-bit app process)** with a PS5, Netflix and Prime Video. Other models and firmware may
differ. Conclusions marked **assumption** are explanations that fit the data but have not been proven.

Contents:

- [Picture sources and return codes](#picture-sources-and-return-codes)
- [The hardware sampler](#the-hardware-sampler)
- [Measure Wait: streaming](#measure-wait-streaming)
- [Measure Wait: Game Mode](#measure-wait-game-mode)
- [Single-point flashes](#single-point-flashes)
- [Black bars](#black-bars)
- [Light in app menus](#light-in-app-menus)
- [Foreground app](#foreground-app)
- [What did not work](#what-did-not-work)
- [Limits that remain](#limits-that-remain)

## Picture sources and return codes

The video plane (`secvideo_api_capture_video_main`) answers differently depending on what is on screen:

| On screen | Plane return code | What the app does |
|---|---|---|
| HDMI source, TV not in Game Mode | `0` (full picture) | uses the plane (area means, best quality) |
| Netflix / Prime Video film playing | `-4` (copy protection) | hardware sampler |
| Netflix / Prime film **paused** | `0` | plane (the paused picture is available) |
| Netflix browse pages, previews (app menu) | `-1` ("not ready") | dark by default, see [Light in app menus](#light-in-app-menus) |
| PS5 with the TV in **Game Mode** | `-4`, **with or without HDCP** on the PS5 | hardware sampler, Game Mode handling |

In Game Mode the sampler marks **every** reading with its `lowInputLag` flag, and the app uses that
flag to detect Game Mode. A PS5 menu and a running game return exactly the same codes and flags, so
**the PS5 menu cannot be told apart from the game**.

**Assumption:** the TV withholds the plane in Game Mode to keep the low-latency path free. The return
code is the same one used for copy protection, but HDCP being off made no difference.

The app never reads protected video. It only uses the TV's own colour-measure interface, which
returns the mean colour of a small block, not an image. Samsung's Hue Sync support uses the same
interface.

## The hardware sampler

Reported by the TV (`ppi_ve_get_rgb_measure_condition`): **2 slots**, **16x16 px** measure block in
a **3840x2160** measure space, settle time **20 ms**. Values are 10-bit RGB.

Cost of the calls, measured in Game Mode: setting a position and reading a value take **about
0.03 ms each**. They do not block, and the wait is kept to within about 0.1 ms. So the rate is set
almost entirely by the wait between "point the slot" and "read it":

| Wait | Readings per second (2 slots) |
|---|---|
| 40 ms | about 44 to 49 |
| 30 ms | about 66 |
| 13 ms | about 114 |

Each reading is one 16x16 spot. In Game Mode the app uses 10 points round the edge, so each point is
refreshed about 2 to 3 times per second at 40 ms. The plane gives an area mean over the whole edge band
instead. That is why the light looks different on the sampler: a small spot can land on a bright
detail or miss it. *Dark Detail* and a deeper *Edge Depth* soften this.

## Measure Wait: streaming

A reading taken too soon after moving a slot returns the colour of the slot's **previous** position
(an "early read"). How soon is too soon:

1. **The first freshness test was misleading.** A test that alternated a slot between a dark and a
   bright spot in a fixed rhythm passed **every wait from 20 down to 13 ms (100 % fresh)**. In normal
   use, 13 ms produced visible flicker in the Netflix menu. A running check found **87 of 534 checks
   early at 13 ms, against 0 of 82 at 20 ms**. **Assumption:** the fixed-rhythm test locked onto a
   lucky phase of the panel refresh. Tests now put a random pause before each move.
2. **Re-read instead of a longer wait.** At the short wait, a reading that jumps far from the point's
   own last value, or matches what the slot just read elsewhere, is read once more after topping up to
   the TV's 20 ms. If the two differ, the first was early and is dropped. In a film at 13 ms: **114
   readings per second, 1285 of 10632 readings dropped as early (about 12 %)**, and 1 early read left
   in 424 double checks.
3. **Auto Measure Wait** (Measure Wait = 0): starts at the TV value, tests on a still picture, uses
   the shortest clean value, then raises it by **+1 ms** on errors and **+2 ms** when in doubt. It never
   lowers it again. The value is stored per firmware and per way the sampler took over.

## Measure Wait: Game Mode

Game Mode needs a much longer wait than streaming.

- At the TV's 20 ms: **51 of 88** checks early. At 40 ms: **0 of 12**. So **40 ms is the safe value**,
  and the app always starts there.
- Still-picture test (paused PS5 game, one dark and one bright spot at the same height, random pauses):

  | Wait | Fresh |
  |---|---|
  | 40, 36, 32, 28 ms | 100 % |
  | 24 ms | 91 % |
  | 20 ms | 62 % |
  | 16 ms | 31 % |
  | 12 ms | 23 % |

- A second still-picture run with the two spots at **different heights** passed 32 and 30 ms (100 %)
  and failed at 28 ms (98.4 %).
- **30 ms still failed while playing.** Of the single-point jumps the app held, **62 % turned out to be
  flashes** (the point was back at its old value on the next reading), against **19 % at 40 ms**
  (795 of 4213 over 29 minutes). Many of the flashed values were exactly the previous reading of
  another point. So these were early reads, even though the still-picture test was clean.
  **Assumption:** the time the sampler needs depends on where the points are and on how the picture
  is changing (position on screen, slot, the order of moves), which a two-spot test does not cover.
- An earlier automatic search that walked the wait down while playing went wrong in a different way.
  It re-read every suspicious value at 40 ms, and in a moving game about 80 to 90 % of batches look
  suspicious. The re-reads ate the time a shorter wait saved, so the search found "no gain" and stayed
  at 40 ms. In Game Mode the app no longer re-reads. A held point is measured again in the very next
  batch instead.

### Measured with a known test video

Still-picture tests and counting during normal play were not reliable enough (see above), so the wait
was measured with a **known picture**: a test video (1920x1080, 60 fps, 20 minutes) that loops a 30 s sequence of 8 colours in 24 pie slices round the screen centre: a
calibration of 8 full-screen colours, a still picture, 100 ms changes, single-slice changes and 50 ms
flashes. A diagnostic build of the service found the calibration by itself, learned the colours as the
TV showed them and compared every reading with what the video showed at that spot. Each loop ran at
one wait (40, 36, 34, 32, 28, 24, 20 ms, shuffled), and every wait needed 3 good loops. A wait that was
clearly worse than 40 ms ended the run early together with every shorter one. The test video and the
diagnostic parts are not in the release; they are kept outside the published code for later
measurements. An **early read** is a reading
that shows what the slot's previous spot showed.

Measuring conditions: S90H (2025 model and firmware), PS5 playing the video from a USB stick in the
Media Gallery, TV Game Mode on, so the video came over HDMI in Game Mode like a game. The PS5 played
it at **60 Hz**. A 120 Hz game was checked separately (below).

| Wait | Early reads | Readings/s |
|---|---|---|
| 40 ms (13 loops) | 0 | 48.9 |
| 36 ms (3 loops) | 0 | 54.9 |
| 34 ms (3 loops, about 1,900 readings) | 0 | 57.0 |
| 32 ms (3 loops) | 2.6 per 1,000 | 60.5 |
| 28 ms (1 loop, then stopped as clearly worse) | 48 per 1,000 | 69.0 |

With 0 early reads in about 1,900 readings, the early-read rate at 34 ms is below about 0.16 %
(95 % confidence). A partial run with an earlier build gave the same picture (32 ms 0.5 to 1.9 %,
28 ms 4 to 8 %, 24 ms 11 to 13 %).

Lessons from building the test (each one distorted a result before it was fixed in the test):

- The calibration clock was late by up to one batch, because a colour is first seen up to one batch
  after it starts. That made 14 % of readings in the fast phase look wrong at every wait. The time
  shift is now fitted per 1 s piece of the loop.
- After a loop at a short wait, the stale reads broke the next calibration. The grey tail and the
  calibration are now always read at 40 ms.
- Pieces left out for many read errors made short waits look better than they were. Pieces are now
  left out only when the video is not readable (too few readings, covered, no fit, player jump).
- In some loops the full-screen calibration colours did not quite match the colours in the pattern
  (up to 29 % unknown readings). The colours are now learned again from each loop's own readings.

A check during normal play in a PS5 game at **120 Hz** (Game Mode) compared 34 ms with
40 ms in 6 shuffled rounds of 20 s each (about 2 min of game time per wait): 40 ms 1 early read in 5,718
readings, 34 ms 2 in 6,800 (49.1 and 58.5 readings/s), so 34 ms was as clean as 40 ms at 120 Hz too. More held
single-point jumps came back at 34 ms (18 % against 13 % at the last fair count). Those are held and
never reach the strip. The test video had no more mixed colours at 34 ms than at 40 ms (0.7 % and
1.3 % in the fast phase), so this is not taken as a read error, but it is not fully explained.

Extra error correction below 34 ms does not pay off: at 32 ms the filter let about 7 of 10 early reads
through to the strip (an early read with a neighbour's colour looks like a real change), and 32 ms
gives only about 6 % more readings than 34 ms (about 10 ms faster per point).

### What the app does in Game Mode

*Game Mode Measure Wait* (settings app, HDMI / PS5 page). **Auto** (default) uses:

1. the value measured for the TV model: **S90H 34 ms**, or else
2. the safe **40 ms** on every other TV.

While playing, a **motion check** counts held jumps that came back **and** whose value matched
another point's previous reading. Those are early reads, moving picture or not. 10 or more per 6,000
readings (about 100 s of play) add +1 ms, and 0.5 % or more add +2 ms. Game content matches another
point now and then even at 40 ms (1 in 5,718 readings), so a test build that raised at 3 per 2,000
went from 34 to 35 ms by chance, and since a raise is kept, it would have crept towards 40 ms. At the
S90H's rate at 34 ms, 10 per 6,000 happens by chance in about 1 of 60,000 windows; 32 ms (about 16 per
window) still raises. The value never goes above 40 ms and is never
lowered. A value set by hand is used as it is. The streaming *Measure Wait* does not apply in Game Mode.
The raised value is stored per firmware, apart from the streaming value; *Test Measure Wait* in the settings app only sets the streaming value. Game Mode always measures 10 points, whatever *Sampler Points* says.

Game Mode is decided by the TV's low-input-lag flag on every reading, not by the app in front. Netflix
over the PS5 therefore runs with the Game Mode values (wait, 10 points, HDMI / PS5 Style, colour and
Colour Areas). An app on the TV itself runs as streaming as long as the TV does not set the flag; on the
S90H tests, Netflix and Prime Video ran as streaming (13 ms, Sampler Points). Should a TV set the flag
for its own apps, they get the slower but safe Game Mode values. Either way the wait is never shorter
than one that was proven: streaming starts at the TV's value, Game Mode at 34 ms (S90H) or 40 ms.

The older still-picture table for Game Mode was removed: it passed 30 ms, which read early values while
playing.

**Assumption, not proven:** the TV gives the low-latency output priority in Game Mode, and the
measure block gets its new position later than in other modes.

## Single-point flashes

A "lone jump" is a large change (more than 150 of 1023) at one point while neither neighbour on the
ring moves the same way within 0.3 s. The app holds the old value until the point's next reading
confirms the jump, or a neighbour does. A real scene cut moves many points at once and passes almost
immediately. A one-reading flash never reaches the strip.

- Streaming: held until the next reading. One flash seen in Prime Video before this existed was a
  single 33 ms reading.
- Game Mode: the held point is measured again in the very next batch (about 0.03 to 0.05 s), so real
  changes are delayed by one batch at most.

## Black bars

- Netflix HDR bars read **0, 1 and 13** (10-bit), not exact zero, so the bar threshold is 24.
- An edge is found by its jump (dark ≤ 60, then lit ≥ 120). A bar must be confirmed on several probes.
  In Game Mode both top and bottom need their own jump (no mirroring).
- When the plane shows a paused film, it reuses the letterbox the sampler found, if the plane confirms
  the bar rows are dark.
- **Bars are reset when another app takes over or Game Mode starts.** Without this, Prime Video's bars
  stayed active for about 3 minutes on the PS5.

## Light in app menus

With *Light in App Menus* off (default), `rc=-1` for **1.5 s** while the sampler runs (1.0 s if the
foreground app just changed) fades the strip out over 0.5 s (`menuFadeMs`, 0 = straight off). A picture right after a menu must last 4 s before it
lights the strip, so previews do not flash. An `rc=-1` shorter than 1.5 s is a gap in the picture, not a
menu, and changes nothing (unless a film ended just before it). A film started from a menu lights after
about 1 s: the plane is asked every 0.5 s, and `rc=-4` must last 0.5 s. Films and paused films keep their light. Console menus in
Game Mode cannot be recognised (see above), so they stay lit.

## Foreground app

`ApplicationManager.GetRunningApplicationsAsync` reports the app in front reliably, for example
`org.tizen.tv-viewer` for HDMI or live TV, `org.tizen.primevideo`, and the TV's home screen. The app
uses it only to reset bars and to speed up the menu detection. Telling the TV's own menus apart this
way would be possible, but no setting uses it yet.

## What did not work

- **Brightness functions in `libvideoenhance`:** `ppi_ve_get_histo_value` always returned 0,
  `ppi_ve_get_framelux_level` always returned 2 (also on a bright picture), and
  `ppi_ve_get_framebacklight` returned `rc=-1`. None of them is usable for scene detection. They were
  called read-only and then removed.
- **No other colour source under copy protection.** A read-only scan of the TV's libraries found no
  other usable interface. `getVideoPostYUV` and the secure capture library (`libtzcapturec`,
  TrustZone) belong to the protected path and are deliberately not used.
- **Shorter waits from a fixed-rhythm test**, and the **in-game search for the wait**: see above.

## Limits that remain

- In Game Mode and in protected apps the strip is built from a few small spots, not from the whole
  edge. It follows the picture more slowly than with HDMI outside Game Mode and can miss small
  details.
- The PS5 menu cannot be told apart from a game.
- The right Game Mode wait is measured per TV model. Only the S90H is measured (34 ms, with a 60 Hz
  test video and in a 120 Hz game). Other TVs stay at the safe 40 ms.
