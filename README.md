# TizenAmbilightZen

[![license: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![fork of dulfer/TizenAmbilight](https://img.shields.io/badge/fork_of-dulfer%2FTizenAmbilight-555)](https://github.com/dulfer/TizenAmbilight)
[![vibecoded with Claude](https://img.shields.io/badge/vibecoded_with-Claude-d97757)](#vibecoded)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-support-ff5e5b?logo=ko-fi&logoColor=white)](https://ko-fi.com/ninjaduck90)

**A calm ambilight for Samsung Tizen TVs, made for streaming apps.** TizenAmbilightZen runs on the TV,
reads the colours at the edges of the picture and sends them to a [WLED](https://kno.wled.ge/) LED
strip behind the TV. Its focus is a quiet, steady glow with Netflix, Disney+ and other DRM apps, where
the original felt too restless.

Deutsch: Bau- und Einrichtungsanleitung in [ANLEITUNG-DE.md](ANLEITUNG-DE.md).

> [!NOTE]
> This is a fork of [dulfer/TizenAmbilight](https://github.com/dulfer/TizenAmbilight), which is itself
> a fork of [TizenAmbilight](https://github.com/RitwickVerma/TizenAmbilight) by Ritwick Verma. The
> capture, the colour pipeline and the Settings app come from those projects; see [Credits](#credits).

## The problem

DRM apps don't let any app read the video picture. TizenAmbilight then falls back to the TV's built-in
colour sampler: a handful of measuring spots, read one after another and far slower than the full
picture. With the upstream build this looked restless on my TV:

* the strip **flickered on still pictures**, because the readings wobble by a few steps even when
  nothing moves;
* single **bad readings** (often during fades) showed as short jumps in one zone;
* changes were **jumpy**: the whole strip moved at once, and slow fades crept along in visible steps;
* the brightness **flash on scene cuts** looked like a glitch with the slow sampler.

## What TizenAmbilightZen does differently

1. **Glitch filter:** each zone keeps its last three distinct readings and uses their median, so a
   single bad reading is dropped.
2. **Deadband:** a zone only changes when a new reading differs by more than a few steps, so noise on a
   still picture stays invisible.
3. **Per-zone glide:** every zone glides to its new colour on its own, slowly for small changes and
   faster for real scene changes, in floating point instead of byte steps.
4. **No flash on cuts** in streaming mode, and a softer glide on scene changes.
5. **Styles:** the same choice for HDMI / PS5 and for streaming (Calm / Balanced / Lively / Responsive)
   and a colour style (Natural / Vivid / Intense), or *Custom* with every value adjustable.
6. **Colour correction for green-heavy strips:** `whiteG` and `yellowFix` take green back in whites and
   in yellow/orange, for COB strips whose green chips are stronger than red.
7. **Smoothing test page** in the Settings app: moving test patterns on the strip
   that keep running while you change values, so you can tune by eye.
8. **Better streaming sampler:** Auto Measure Wait tests how fast this TV's sampler can go and re-reads
   suspicious values instead of showing them. Black bars of wide films are found and followed, single
   one-reading flashes are held back, and the light goes out in app menus unless you want it there.
9. **Game Mode on TVs that hide the picture there** (seen on the S90H with a PS5): detected
   automatically and measured with safe timing and the HDMI / PS5 Style. It is still a few small spots,
   so it is slower than HDMI outside Game Mode, and console menus cannot be told apart from games.
10. **Colour Areas** (default *Detailed*): *Grouped* lets neighbouring areas with similar colours light
    up as one calm block while strong colour edges stay; *Dominant* (HDMI only) shows each block's
    strongest colour instead of the average. For HDMI / PS5 and, as Detailed / Grouped, for streaming.
11. **Focus on Motion** (streaming, default off; always on in Game Mode): one of the TV's two measuring
    slots follows the spot that changes most, so moving edges are measured several times as often.
12. **Dark Detail** (streaming and Game Mode on the sampler, default off): in dark areas each point also
    measures two spots beside it and shows the average, so faint lights in star fields and night skies
    glow steadily instead of being missed. Dark areas then react about half a second slower.
13. **Web Panel** (default off): all settings in the browser of a phone or PC in your home network, with a
    PIN you set on the TV. Changes apply at once, and test patterns can be started from the phone.
14. **Home Assistant** (default off): a small local API with its own token to switch or pause the light and read
    its status, for example to share one strip with Hyperion. Guide: [docs/home-assistant.md](docs/home-assistant.md).
15. **MQTT** (default off): the TV appears in Home Assistant by itself, with a control for every light setting.
    Guide: [docs/mqtt.md](docs/mqtt.md).

What every style and setting does: **[Settings guide](docs/settings-guide.md)**. What we measured on
the TV and why the sampler works the way it does: **[Field findings](docs/findings-s90h.md)**.

Everything is adjustable on the TV in the **TizenAmbilightZen Settings** app, with one page each for
*HDMI / PS5*, *Streaming* and *Colours*. The full-picture path (YouTube, Jellyfin, games, live TV) can use the same
glide.

To use the **Web Panel**, open *Web Panel* in the Settings app, turn it on, and type the address shown there
into a browser. The connection is not encrypted, so keep it in your home network: never forward the port
in your router, and use a PIN you use nowhere else. Details: [Settings guide](docs/settings-guide.md#web-panel-page)
and [SECURITY.md](SECURITY.md).

## Install

There is no ready-made package; you build and sign it yourself (a Samsung partner certificate is
needed for the capture libraries). The short version is in [ANLEITUNG-DE.md](ANLEITUNG-DE.md), the full
details (compatibility, signing, all settings, troubleshooting) in the
[upstream reference](docs/upstream-README.md), [docs/configuration.md](docs/configuration.md) and
[docs/development.md](docs/development.md).

1. Optional: copy `TizenAmbilightZen/config.example.json` to `TizenAmbilightZen/config.json` and enter your
   values; they become the defaults inside your own build. `config.json` is gitignored, so release
   packages never contain one.
2. Build both packages:
   ```bash
   dotnet msbuild TizenAmbilightZen/TizenAmbilightZen.csproj -restore -t:Rebuild -p:Configuration=Release
   dotnet msbuild TizenAmbilightZen.Settings/TizenAmbilightZen.Settings.csproj -restore -t:Rebuild -p:Configuration=Release
   ```
3. Install **both** `.tpk` files with [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung), which
   signs them for your TV (or sign and install them yourself with Tizen Studio). Use the same
   certificate for both, or the Settings app cannot reach the service.
4. Open **TizenAmbilightZen Settings** on the TV. On the first start a **setup assistant** searches for
   your WLED controller, asks for the LEDs per side, start and direction and a Streaming preset, then turns on the
   edge colour test. If the original TizenAmbilight is still installed (signed with the same
   certificate), it offers to **import** its settings instead.

TizenAmbilightZen has its own package ids (`dev.ninjaduck90.TizenAmbilightZen` and
`dev.ninjaduck90.TizenAmbilightZenSettings`), so on the TV it shows up as its own app. **If the
original TizenAmbilight is installed, uninstall it and its Ambilight Settings app first**; otherwise
both services would drive the strip at the same time. Settings made in the old Settings app are not
carried over unless you import them: install TizenAmbilightZen first, import on its first start
(or later under *More*), then uninstall the original.

## Tested on

A Samsung S90H OLED (2025, Tizen 10) with a 68-LED WLED COB strip (22 / 12 / 22 / 12) on a Gledopto
controller, with Netflix, Prime Video and a PS5. Other TVs should behave like the upstream project; the
sampler timings are tested on each TV and fall back to safe values. See the upstream
[compatibility notes](docs/upstream-README.md#compatibility).

## Vibecoded

The changes in this fork were written with AI assistance (Claude). The ideas, the tuning and all tests
on the TV are mine, but the code was not reviewed line by line by a professional developer. Use at your
own risk.

## Credits

* **Original project:** [TizenAmbilight](https://github.com/RitwickVerma/TizenAmbilight) by
  [Ritwick Verma](https://github.com/RitwickVerma) ([GitLab](https://gitlab.com/ritwick7/TizenAmbilight)):
  capture, colour pipeline, WLED output and nearly all of the code base.
* **Fork:** [dulfer/TizenAmbilight](https://github.com/dulfer/TizenAmbilight) by Dirk Dulfer: S95B /
  Tizen 6.5 hardware sampler path, DRM playback and the on-TV Settings app.
* **TizenAmbilightZen:** [ninjaduck90](https://github.com/ninjaduck90): calm streaming mode, presets,
  per-zone glide, colour correction and the smoothing test page.

The upstream projects in turn build on [Hyperion](https://github.com/hyperion-project/hyperion.ng),
[HyperHDR](https://github.com/awawa-dev/HyperHDR), [WLED](https://github.com/wled/WLED),
[HyperTizen](https://github.com/reisxd/HyperTizen) and [TizenGlow](https://github.com/DuckieOnQuacks/TizenGlow).

## Issues and contributions

Problems with this version: [issues here](https://github.com/ninjaduck90/TizenAmbilightZen/issues).
Problems that also happen with the original app are better reported upstream.

## Support

If TizenAmbilightZen makes your evenings calmer, you can buy me a coffee on
[Ko-fi](https://ko-fi.com/ninjaduck90). Completely optional.

## License

[MIT](LICENSE). The original copyright notice of Ritwick Verma is kept; changes in this fork are
© ninjaduck90. Not affiliated with or endorsed by Samsung.
