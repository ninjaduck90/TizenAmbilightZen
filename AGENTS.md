# AGENTS.md

Not a web app: a headless Tizen .NET service app (C#, `tizen90`) that runs on the TV, plus host-side Python helpers and a host-side .NET test harness. Default branch: `master`. Public repo: never add IPs/hostnames/credentials to any file.

## Run
Build (needs .NET 8 SDK only; `Tizen.NET.Sdk/1.1.9` restored from NuGet, no Tizen Studio). If the host has no SDK, use `podman run --rm -v "$PWD":/src:Z -w /src mcr.microsoft.com/dotnet/sdk:8.0 ...`:
```bash
dotnet msbuild TizenAmbilightZen/TizenAmbilightZen.csproj -restore -t:Rebuild -p:Configuration=Release -v:m
```
Output: `TizenAmbilightZen/bin/Release/tizen90/dev.ninjaduck90.TizenAmbilightZen-1.2.2.tpk` (log prints `is signed with Default Certificates!`; that TPK installs on no retail TV until re-signed).
Settings: `TizenAmbilightZen/config.json` (gitignored, holds LAN addresses) is bundled as `res/config.json`; without it the committed template `config.example.json` ships instead. Local settings may select the S95B sampler; never overwrite them with the template or commit them.

Helpers (host side, plain `python3`, stdlib only):
```bash
python3 tools/control-server.py [--bind ADDR] [--port 8792] [--file /tmp/amb-control]
python3 tools/stats-receiver.py [--port 8791] [--out ./ambstats] [--bind ADDR] [--max-body N] [--allow-name NAME]
python3 tools/check-secrets.py --staged    # pre-commit; --all scans the whole tree
python3 tools/check-apps2samsung.py        # catalog entry find strings vs config.example.json
```
Signing/install/run needs a real TV and a Samsung partner distributor certificate covering its DUID. Tizen Studio is optional: Apps2Samsung CLI can prepare/reuse a partner profile and re-sign/install a local TPK. See [SDK-free signing](docs/development.md#sdk-free-signing-with-apps2samsung-cli). Reuse the saved profile and author key; never force a new login for each build. If the Git-excluded `LOCAL-TV-CONFIG.md` exists, use its private profile/tool references without copying them into tracked files. Check current tool/device availability rather than assuming this host has no TV access.

Never install while the app is capturing. Send `pause`, then require fresh telemetry with `last_status: "paused by control channel (no capture calls)"` and `ppi.sampler_running: false` before replacing a running sampler build. A successful control GET or UDP send alone proves neither capture is idle nor WLED received anything.

## Supported capture paths
- S84F / Tizen 9: full-frame `video_plane` (default), with automatic `ppi_ve_*` sampler fallback after repeated DRM `rc=-4`. Preserve this default and pipeline when changing S95B support.
- S95B (`QE55S95BATXXN`) / Tizen 6.5: explicitly set `captureBackend: "ppi"` (live token `backend=2`), using `cs_ve_*`. The existing `tizen90` build runs as a 32-bit process without retargeting. Forced sampler startup must not depend on the video-plane library.
- `RgbMeasureApi.Discover` resolves complete condition/position/pixel families only: below Tizen 7 prefer `cs_ve`, then `ve`, then `ppi_ve`; otherwise prefer `ppi_ve`, then `ve`, then `cs_ve`. Version orders candidates; exported symbols and valid condition responses determine usability. Never mix exports from different families.
- Keep condition validation, padded native buffers, reported slot bounds and single-thread native-call ownership intact. The plane's ARM32 struct is not portable to 64-bit; keep its pointer-size guard.
- S95B verified values: two slots, 16x16 blocks, 3840x2160 coordinates, 20 ms reported settle. Use reported values, not model-specific constants. About 99 readings/s between bar probes means about 8 updates/s per spot at 12 spots, not 99 full frames/s.
- Sampler RGB does not use the plane's PQ decode or gamut conversion. Neutral S95B setup and limitations: [README](docs/upstream-README.md#s95b-setup-build-v7), [configuration](docs/configuration.md#older-tv-hardware-sampler).
- Verified on S95B: non-protected native AVPlay red/green/blue/white/black through actual WLED live pixels, plus four logical edge midpoints. Full-frame capture, protected streaming, HDMI, standby/wake, cold-boot autostart and physical strip alignment are not verified; do not claim otherwise.
- Validate receipt using WLED `/json/info` (`live`, `lm`, `lip`) and `/ws` live pixel preview, not just app send counters. TV shell/dlog may be restricted; use app telemetry and supported application/inspector APIs rather than treating empty shell output as success. Do not change TV content or install helpers for documentation-only work.

## Test
- Framework: custom console harness `decoder-selftest/` (`net8.0`, no xUnit/NUnit); exits non-zero on any FAIL. Prints `PASSED n  FAILED m`.
- No test data files: every case builds its input in `SelfTestMain.cs`.
- The harness compiles the *same* source files the app uses (`ZoneEngine`, `WledOutput`, `Json`, `VideoPlaneCapture`, `ConfigFile`, `PowerState`, `RgbMeasureApi`, `PpiCapture`, `UserSettings`, plus `../TizenAmbilightZen.Settings/src/SettingsModel.cs`) via `<Compile Include="../TizenAmbilightZen/src/...">`. Add a new shared file there or the harness will not see it. API-family discovery and condition guards are host-tested; native capture calls still need the TV.
- No mocking framework. The Tizen/P-Invoke layer (`VideoPlaneCapture` and `PpiCapture` native calls, the HTTP part of `PowerState`, `Preference`) is not unit tested.

Canonical command:
```bash
cd decoder-selftest
dotnet run --project DecoderSelfTest.csproj
```
Expected: `FAILED 0`.

CI: `.gitlab-ci.yml` (lint job + one .NET build-and-test job; runs on the linked shared runner). The GitLab project push-mirrors every branch and tag to GitHub, where `.github/workflows/ci.yml` repeats the checks and `release.yml` publishes a GitHub Release with the TPK on a `vX.Y.Z` tag that must equal the manifest version. Apps2Samsung installs from that GitHub release.

## Source modules
| Path | Responsibility |
|---|---|
| `TizenAmbilightZen/src/Program.cs` | `App` (ServiceApplication entry), `Ambilight.Run` startup and the main loop. `Ambilight` is a `static partial class`, also split across config, control, I/O, lifecycle, telemetry and sampler glue files below. |
| `TizenAmbilightZen/src/Config.cs` | `Config` fields, `ReadConfig` defaults/clamps, Preference > config.json > default lookup. |
| `TizenAmbilightZen/src/ConfigFile.cs` | First-party flat-JSON reader for `res/config.json` (no Tizen deps; tested in the harness). |
| `TizenAmbilightZen/src/Control.cs` | Live control-token parser (`ApplyControl`). |
| `TizenAmbilightZen/src/Io.cs` | Network worker threads (control poll, power poll, stats POST), platform/firmware detection. |
| `TizenAmbilightZen/src/Lifecycle.cs` | Shutdown, log flush, blackout hold. |
| `TizenAmbilightZen/src/Telemetry.cs` | `Stats` and the report builders. |
| `TizenAmbilightZen/src/VideoPlaneCapture.cs` | Default backend: `dlopen`s `libvideo-capture`, fills NV12 buffers, YUV to RGB with HDR/gamut handling. |
| `TizenAmbilightZen/src/RgbMeasureApi.cs` | Host-testable RGB-measure family discovery and condition validation. |
| `TizenAmbilightZen/src/PpiCapture.cs` | Independent hardware sampler: native loading, geometry, sampler thread, bar/freshness probes and telemetry. |
| `TizenAmbilightZen/src/PpiBackend.cs` | Main-loop sampler initialization, DRM handover and content-signature helpers. |
| `TizenAmbilightZen/src/SettleAuto.cs` | Auto Measure Wait: finds, stores and re-checks the sampler's wait. |
| `TizenAmbilightZen/src/LifeSign.cs` | Notes how the service ended, for *Last Stop* (harness-tested). |
| `TizenAmbilightZen/src/StillPicture.cs` | How long the plane's picture has been still, for *Light Off on Still Picture* (harness-tested). |
| `TizenAmbilightZen/src/PlaneGate.cs` | When the plane's answers start the sampler, and when a picture after an app menu is held dark (harness-tested). |
| `TizenAmbilightZen/src/ForegroundProbe.cs` | Read-only: which kind of app is in front. |
| `TizenAmbilightZen/src/Glide.cs`, `ColourAreas.cs` | Per-zone glide; grouping of neighbouring areas (harness-tested). |
| `TizenAmbilightZen/src/ZoneEngine.cs` | Perimeter zone layout, per-zone averaging, smoothing/tone `Colors` helpers. |
| `TizenAmbilightZen/src/WledOutput.cs` | WLED DRGB UDP packet building/sending, blackout hold. |
| `TizenAmbilightZen/src/PowerState.cs` | Reads the TV's own local power-state API (`powerStateUrl`); fails toward "on". |
| `TizenAmbilightZen/src/UserSettings.cs` | Shared file IPC with the Settings app: `settings.json` (atomic write/read), `ui-active` heartbeat, `status.json`, strict IPv4. No Tizen deps. |
| `TizenAmbilightZen/src/SettingsLink.cs` | Service side of the Settings app: edge colour test while the heartbeat says `test`, `status.json` only while the app is open. |
| `TizenAmbilightZen/src/WebPanel.cs`, `WebPages.cs` | Optional settings page over HTTP with a PIN: one low-priority thread, no Tizen deps, harness-tested on real sockets. |
| `TizenAmbilightZen/src/WebSettings.cs` | The panel's menu, values and checks on top of the Settings app's `SettingsModel.cs`, which is compiled into the service for it. A new setting in the model appears in the panel by itself. |
| `TizenAmbilightZen/src/WebApi.cs` | Local API for Home Assistant (`/api/...`, bearer token) on the web panel's thread. Public interface, documented in `docs/home-assistant.md`: keep names and answers stable. |
| `TizenAmbilightZen/src/MqttClient.cs` | Minimal first-party MQTT 3.1.1 client (QoS 0, blocking, one thread). |
| `TizenAmbilightZen/src/MqttBridge.cs` | Optional MQTT connection with Home Assistant discovery; its settings come from `WebSettings.MqttItems`, so a new light setting appears by itself and an access setting must be kept out in `WebSettings.Access`. Topics and ids are documented in `docs/mqtt.md`: keep them stable. |
| `TizenAmbilightZen/src/WledSearch.cs` | Finds WLEDs: mDNS (own small parser) and `/json/info` on the addresses of the home network. No Tizen deps. |
| `TizenAmbilightZen/src/WledWatch.cs` | One low-priority thread: remembers the WLED's id, finds it again at a new address, runs the Settings app's search (heartbeat `find:<n>`, list in `status.json`). |
| `TizenAmbilightZen/src/WebLink.cs` | Starts and stops MQTT and the web panel from the I/O worker and builds its status JSON. Nothing here runs on the render loop. |
| `TizenAmbilightZen.Settings/` | On-TV NUI settings app (`dotnet-nui`, package and appid `dev.ninjaduck90.TizenAmbilightZenSettings`), its own TPK (Pitfall 20). `SettingsModel.cs` (menu, values, persistence; harness-tested), `Ui.cs` (theme, rows, popups), `SettingsApp.cs` (screen, keys, heartbeat, launches the service). |
| `TizenAmbilightZen/src/Json.cs` | Minimal first-party JSON writer for telemetry. |
| `decoder-selftest/SelfTestMain.cs` | Host harness `Main`: zones, colours, DRGB packet, glide, sampler timing, settings, web panel, API and MQTT (sockets included). |
| `tools/control-server.py` | Read-only HTTP GET server that serves the control-token body from a local file. |
| `tools/stats-receiver.py` | HTTP receiver for telemetry POSTs (`/probe`) and frame dumps (`/file`). |
| `tools/check-secrets.py` | Credential-shape scanner (`--staged` / `--all`), exit 1 on findings. |
| `tools/check-apps2samsung.py` | Verifies `packaging/apps2samsung/*.json` `user_settings` find strings occur exactly once in `config.example.json`. |
| `docs/` | `how-it-works.md`, `configuration.md` (all keys and tokens), `development.md` (build, signing, tests, release). |

## Data flow
- In repo: all source, `tizen-manifest.xml` (appid `dev.ritwickverma.TizenAmbilight` since v5, was `io.gh.hermes.TizenAmbilight`; service app, `on-boot=true`, `auto-restart=true`, privileges `internet` + `network.get`), `TizenAmbilightZen.Settings/tizen-manifest.xml` (separate package `dev.ritwickverma.AmbilightSettings`, same version, privilege `appmanager.launch`).
- Not in repo: signing certs/profiles (`.gitignore` covers `*.p12 *.pem *.key certs/ profiles.xml` etc.), `TizenAmbilightZen/config.json`, runtime logs, telemetry output (`--out` dir: `latest.json`, `history.log`, `appframe_Y|C`).
- Runtime path: TV video plane (960x540 NV12) -> N perimeter zones (default = `ledCount`, else 73) -> colour/tone pipeline -> one WLED DRGB UDP datagram per frame (port 21324; byte0 `0x02`, byte1 timeout s, then RGB per LED).
- S95B path: video processor RGB-measure slots -> rolling perimeter spot measurements -> interpolate over N zones -> shared smoothing/tone/WLED output. No captured frame or NV12 dump exists on this path. Missing plane/file libraries must not block live control or telemetry.
- Control channel: app GETs `controlUrl` every 250 ms; body is comma-separated tokens (`pause`, `run`, `hdr=1`, `backend=2`, `shutdown=1`, ...). Full token and settings list: `docs/configuration.md`. Tokens are **one-shot**; an omitted token keeps its last value.
- TV settings: precedence Preference > `settings.json` (service package's `shared/trusted`, written by the Settings app, survives updates) > `res/config.json` > default. The service polls its mtime/size every 1 s and applies only changed fields, so live control tokens survive. Heartbeat `ui-active` (fresh = 6 s), `status.json`, `defaults.json` (service's bundled config, which the Settings package cannot read) and `service-error.txt` share the same dir; no listener between the apps. Both packages must be signed with the same author certificate.
- Local pause file: `/tmp/amb-control` (default of `tools/control-server.py`).
- Telemetry: app POSTs JSON every `statsIntervalSec` to `<probeEndpoint>/probe`.
- All endpoints except the web panel and the local API are unauthenticated by design (SECURITY.md); do not add listeners that bind to all interfaces by default. The web panel (`webPanel`) and the API (`apiEnabled`) are off by default; off must stay free: no thread, no socket.
- Deployment: Apps2Samsung (catalog entry in `packaging/apps2samsung/`, re-signs per TV) or manual (sign with your own profile, `tizen install`). Endpoints `wledIp`/`controlUrl`/`probeEndpoint` default to empty = disabled.

## Code conventions
- C#: block-scoped `namespace TizenAmbilight { }` in every src file, `public static class` per concern, XML `///` doc comments that record *why* (several describe past bugs). No analyzers/`.editorconfig`/formatter in repo. Zero NuGet dependencies by design; keep it that way.
- `CS0649` is suppressed in the app csproj (`NoWarn`).
- `Ambilight.Version` in `Program.cs` is `"v" +` the manifest version; bump all three together whenever behaviour changes (CI checks they match). Documentation-only changes do not need a version bump.
- Control tokens take numbers only; validate ranges in the `Control.cs` token switch. A new end-user tunable also gets a `config.json` key; if it belongs in the Apps2Samsung form, add the line to `config.example.json` and a field to the catalog entry, then run `tools/check-apps2samsung.py`.
- Python: stdlib `argparse` + `http.server`, shebang `python3`; no linter or type checker configured.
- Commits: no enforced style; history uses `type: summary` (`security:`, `gitignore:`) with an explanatory body. Use conventional commits.
- Never commit certs, keystores, tokens; run `python3 tools/check-secrets.py --staged` first.

## Pitfalls
1. `tizen install` SIGKILLs the app; mid-capture this wedges the TV scaler (every later capture returns `rc=-2` until a TV power cycle; README: 3 of 3 deploys). Always set `pause` first (`a57ffb8`; `tools/control-server.py` docstring).
2. Control tokens with non-numeric values are silently dropped (`double.TryParse` then `continue`); NaN/Infinity are rejected explicitly. A string token looks implemented and does nothing (`a57ffb8`, `Program.cs` token parser comment).
3. Capture `rc=-1` right after start is normal "not ready"; `-2` is wedge; `-4` is DRM content: after 3 in a row the app falls back to the `libvideoenhance` RGB sampler (`PpiCapture.cs`, `PpiBackend.cs`; README "DRM content"). Never address a measure slot at or above the selected family's reported count (a wrong index may wedge the TV like `rc=-2`), and never claim the render fps as the sampler's rate. Forced S95B sampling is independent of DRM refusals. Hand-back to the plane applies only to automatic fallback; seen once on the S84F as a static-scene `rc=0` flip, never at the real end of protected playback.
4. A stale frame is not a live frame: a paused video leaves its last plane, so capture keeps succeeding. Stale-signature fade exists for this (`a57ffb8`).
5. Unwritten LEDs keep WLED's own output: write unused LEDs black every frame; a single blackout datagram expires, so blanking re-sends at most once per second (`BlackoutHoldMs` must stay well under the blackout timeout byte) (`a57ffb8`, `WledOutput.cs`, `Program.cs`).
6. Every picture source must call `NoteGoodFrame()`, or the strip is never blanked after a stall (a since removed backend forgot it, `a57ffb8`).
7. Standby sleep used a process-lifetime counter (`st.PowerSkipped`), so after the first standby every later one slept long; use the per-episode counter (`a57ffb8`, `Program.cs` comment).
8. Zone sampling over the full active height made all zones on a side edge identical; each side zone must keep its own vertical segment (`a57ffb8`, `ZoneEngine.cs`).
9. `Ambilight.Version` stayed `v3` through major behaviour changes and made build ID useless (`a57ffb8`, `Program.cs` comment).
10. Do not apply the PQ transfer per channel (invents saturation); matrix in code domain, tone-map luma, scale RGB by one factor. `gain>1` clips; raise brightness via `gamma` (`a57ffb8`, README "Colour handling").
11. The letterbox row test gives false positives on the reference TV (observed cropping 25% of the picture). Since v5 rows are behind `barRows` (default 0); `bars` still drives pillarbox columns (`docs/how-it-works.md`).
12. The Tizen SDK's default resource glob is Windows-only (`res\**\*`), so the icon never entered the TPK on Linux; the csproj declares `TizenTpkFiles` explicitly (`a57ffb8`, csproj comment).
13. `stats-receiver.py` once accepted arbitrary file basenames and unbounded bodies; it now has an allow-list (400) and body cap (413). `control-server.py` is GET-only and answers writes with 405 (`9ceb0b9`).
14. WLED `ota.lock` only takes the password under key `psk`; `pwd` belongs to the secure store and is silently ignored via `/json/cfg` (`9ceb0b9`).
15. `.gitignore` originally covered certs but not `.env`/`*.cred`/`*.key`/`credentials.json`, so a token could have been committed (`10812e7`).
16. `decoder-selftest` failed to build until `VideoPlaneCapture.cs` was added to its csproj (`4bca230`): every shared file must be listed there.
17. Before v5 the owner's LAN addresses were compiled-in defaults (still in git history before `23c4bdb`); every other install would have sent UDP/HTTP to them. Defaults must stay empty.
18. Startup once gated the loop on a library the chosen source did not need. Build v7 removes the sampler dependency and keeps control/telemetry alive after plane initialization failure. Do not reintroduce a startup wait loop that makes `backend=2` or `pause` unreachable.
19. Apps2Samsung patches `res/config.json` by exact find/replace on `config.example.json` lines; reformatting those lines breaks every install (`tools/check-apps2samsung.py` guards it). It reads package ids only from `config.xml`, so its "remove old version" option does nothing for a TPK, and it does not stop the running app before reinstalling (Pitfall 1).
20. Never merge the Settings app back into the service TPK. On the S95B, updating a package that holds a service app and a UI app leaves the service stuck in the .NET launcher (managed `Main` never runs, no telemetry; kill/relaunch does not help, only installing a single-app package recovers). Two single-app packages update cleanly; they share files via the service's `shared/trusted`. Do not reuse an app id that was once registered in another package: the TV refuses it with `[118, -22]` (why the Settings id is `dev.ritwickverma.AmbilightSettings`, not `...TizenAmbilight.settings`). A silent service now still reports `booting`/`startup_failed` phases once `Main` runs.
