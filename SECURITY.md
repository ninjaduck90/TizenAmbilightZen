# Security Policy

## Reporting a vulnerability

For this fork, use GitHub's private vulnerability reporting on [github.com/ninjaduck90/TizenAmbilightZen](https://github.com/ninjaduck90/TizenAmbilightZen/security)
(`Security → Report a vulnerability`). If the issue is in code this fork did not change, please also
report it to the original project ([GitLab](https://gitlab.com/ritwick7/TizenAmbilight)).

Please include the affected file/function, what an attacker gains, and the minimal reproducer.
There is no bounty. Expect an acknowledgement, and a fix or a reasoned "won't fix" — this is a
one-person project with no support contract.

## Threat model — read this before deploying

**This software is built for a trusted LAN and, apart from the web panel's PIN and the local API's token, authenticates nothing.** That is a deliberate
trade-off, and it is the single most important thing to understand about it:

| Surface | What it is | Who can reach it |
|---|---|---|
| Capture (`secvideo_api_capture_*`) | runs in-process on the TV | the app only |
| WLED DRGB output | UDP :21324, **no authentication in the protocol** | anyone on the LAN can also send it, and WLED cannot tell senders apart |
| Control channel (`<controlUrl>`) | HTTP GET of a plain-text token body | anyone who can reach the host |
| Telemetry (`<probeEndpoint>/probe`) | unauthenticated HTTP POST of JSON | anyone who can reach the host |
| Web panel (TCP 8790, **off by default**) | shows and changes the settings over plain HTTP, six-digit PIN | home network addresses only (private IPv4 ranges), and only while it is on |
| Local API (TCP 8790, **off by default**) | switches and pauses the light, reads its status, over plain HTTP with a 128-bit random token | home network addresses only, and only while it is on |
| MQTT (**off by default**) | outgoing connection to a broker in the home network, plain TCP, user name and password | whoever may write to that broker can change the light settings |
| WLED search | mDNS question to the home network and an HTTP GET of `/json/info` to its addresses (also the stored WLED address's network), private IPv4 ranges only | only when you search, or when the known WLED stops answering |
| WLED check | TCP connection to the stored WLED once a minute, `/json/info` every ten minutes | the stored WLED only |
| TV local API (`127.0.0.1:8001`) | polled for power state | the app only (loopback) |

A found WLED is recognised by its MAC address, which a device in your network could imitate to receive the light data.

Out of the box the app sends nothing anywhere: `wledIp`, `controlUrl` and `probeEndpoint` are empty
until you set them (the setup assistant searches for a WLED once you start it), and the app opens no listening socket on the TV unless you turn the web panel or the local API on.

The web panel speaks plain HTTP: someone who can record traffic in your network can read the PIN. Use a
PIN you use nowhere else, and never forward the port. The panel can also be reachable while the TV is in standby (seen on the S90H). The PIN is stored as text in `settings.json` on
the TV and is never logged, sent with the telemetry or shown in the browser.

Someone who gets in can change the light settings and nothing else: every value is checked on the TV
against the same list and ranges as the Settings app, the WLED address must be in the home network, and
the control and telemetry URLs, the port and the PIN cannot be changed there. Requests triggered by other
web pages are refused (login cookie bound to this page, own request header, address checked). After five
wrong PINs the login is locked for a minute, then longer; a device in your network can use that to keep
you from logging in, not to get in.

The local API ([docs/home-assistant.md](docs/home-assistant.md)) needs its token on every request, and the token opens
nothing but switching, pausing and the status. It too can be read by someone recording the network; *New Token* in the
Settings app replaces it. It is stored as text in `settings.json`, shown on the TV and to a logged-in web panel, and never logged
or sent with the telemetry.

MQTT ([docs/mqtt.md](docs/mqtt.md)) opens no port. The broker password travels unencrypted, from the browser to the TV and from the TV to
the broker, and is stored as text in `settings.json`; it is never shown again, logged or sent with the telemetry. Through the broker only
light settings can be changed, with the same checks as in the panel: not the WLED address, the PIN, the token, or the
switches of the panel, the API and MQTT itself.

Consequences you should accept knowingly:

* **Do not expose the control or telemetry ports to an untrusted network** (no port forwarding, no
  DMZ, no public reverse proxy). They are unauthenticated file-read and file-write endpoints.
* The app's control body includes **`shutdown=1`**, which terminates the service. It is intended for
  the operator, not the network.
* DRGB is **last-packet-wins** and carries no authentication, so anyone on the LAN can drive the
  strip, and WLED cannot distinguish your traffic from theirs.
* The TV's own HTTP API is likewise unauthenticated. If a hostile device is on your LAN the TV, the
  strip and this app are all in scope — segment them (separate SSID/VLAN) rather than assuming any
  of this is safe.

If you need authenticated ambilight control, put the control and telemetry endpoints behind your own
reverse proxy with auth, or bind them to a private interface. See
`tools/stats-receiver.py --bind` / `--max-body` / `--allow-name` for the collector's own limits.

## Never commit credentials

This repository must contain **no** signing certificates, keystores, tokens or passwords —
`.gitignore` covers the usual shapes and this is enforced client-side, because GitLab's server-side
secret push protection is not available on the free tier:

```bash
python3 tools/check-secrets.py --staged     # pre-commit
python3 tools/check-secrets.py --all        # whole tree
```

A Tizen signing profile or `.p12` leaked here would let anyone sign an app for a device that trusts
that certificate. Keep them outside the tree entirely.

Your own `TizenAmbilightZen/config.json` holds LAN addresses and is gitignored for that reason. Release
TPKs ship only the empty template, `config.example.json`.

## Firmware update path

If this app drives a WLED controller, note that **WLED's HTTP API is unauthenticated by default**:
an attacker on the LAN can both replace the OTA password and (with it) flash arbitrary firmware.
The mitigation is `ota.lock` — which makes the OTA/WiFi configuration only accepted from WLED's
secure store rather than from `/json/cfg`. This is a controller-side setting, not something this
app can enforce.

## Supported versions

The latest release and `master`. The capture ABI this depends on is reverse-engineered and
unversioned, so older builds are not supported artifacts: update before reporting.
