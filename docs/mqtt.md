# Every setting in Home Assistant (MQTT)

With MQTT the TV appears in Home Assistant **by itself**, as one device with a control for every light setting. No YAML,
nothing to copy. It is off by default and needs version 1.5.0 or later of **both** apps on the TV.

| | [Local API](home-assistant.md) | MQTT (this page) |
|---|---|---|
| What you get | on/off, pause, status | all of that and every light setting |
| Set-up in Home Assistant | paste a block of YAML | none |
| You need | nothing else | an MQTT broker |

Both can run side by side. Then on/off and pause exist twice in Home Assistant; if you do not want that, remove the YAML block and
turn the Local API off.

## 1. The broker

If the *MQTT* integration already works in Home Assistant, you have one. Otherwise: *Settings → Apps → Install app →
Mosquitto broker*, install and start it, then *Settings → Devices & services* and add the discovered *MQTT*.

The TV needs a user name and password for it. With the Mosquitto app every Home Assistant user works; make one
of its own under *Settings → People → Users*, for example `ambilight` (not `homeassistant` or `addons`, those
are reserved), and use its password nowhere else.

## 2. On the TV

1. Open **TizenAmbilightZen Settings**, turn on the **Web Panel** and open its address in a browser: typing is easier there. You can
   also do everything on the TV, on the page **MQTT**; user name and password then open the TV's on-screen keyboard.
2. Open the page **MQTT** and fill in
   - **Broker Address**: with the Mosquitto app the IP address of Home Assistant, for example `192.168.1.10`,
   - **User Name** and **Password**, each with *Save*.
3. Turn on **MQTT**. After a few seconds **Connection** says `Connected.`; if not, it says why.

You can turn the Web Panel off again afterwards.

## 3. In Home Assistant

*Settings → Devices & services → MQTT* now lists the device **TV AmbilightZen**. Its page shows

- **Controls**: *Ambilight* (on/off, stored), *Ambilight Pause* (not stored, for sharing the strip) and the three styles,
- **Configuration**: all other settings, named by their page in the Settings app, such as *Colours: Gamma*,
- **Diagnostic**: status text, screen on or standby, updates per second, picture source in use, last stop and memory.

Good to know:

- A setting that is **unavailable** has no effect at the moment, like the greyed-out rows in the Settings app. *Colours: Gamma*,
  for example, needs *Colour Style* on *Custom* and *Auto Brightness* off. Home Assistant cannot show the reason; the
  Settings app and the Web Panel name it beside the setting.
- `(0 = Auto)` or `(0 = Off)` in a name says what 0 means.
- *Test Pattern* and *Edge Colour Test* end by themselves after five minutes.
- Changes made on the TV or in the Web Panel show up after about a second, and the other way round.

Example: calm light in the evening.

```yaml
alias: Calm ambilight in the evening
triggers:
  - trigger: time
    at: "21:00:00"
actions:
  - action: select.select_option
    target:
      entity_id: select.tv_ambilightzen_ppi_preset
    data:
      option: Calm
```

## What stays on the TV

Everything about access, and where the light is sent: the WLED address, Web Panel, Local API and MQTT themselves with PIN, token
and password. Also *Test Measure Wait*, *Restart Service*, import and reset.

## If it does not work

| **Connection** says | Try this |
|---|---|
| `Nothing listens on ...` | is the broker started? Is the port 1883? |
| `No answer from ...` | wrong address, or the TV is in another (guest) network |
| `The broker refuses the user name or password.` | type both again in the Web Panel. The TV tries again once a minute, and at once after a change |
| `The broker must be in your home network.` | only private IPv4 addresses are allowed, no names such as `homeassistant.local` |
| `Connected.` but no device | is the *MQTT* integration set up in Home Assistant, and discovery on with the prefix `homeassistant`? |

**Everything is unavailable while the TV is off:** the TV decides whether its network stays on in standby. If it goes away, Home
Assistant shows this after 45 seconds, and the TV connects again when it is back.

**Remove the device:** turn MQTT off on the TV first, then *Delete* on the device's page in Home Assistant. *Reset Settings* on the TV gives the TV a new
id when MQTT is turned on again; delete the old device then.

## Topics, for other systems

`<id>` is made at the first switch-on (key `mqttId`). Everything is published retained, QoS 0.

| Topic | Content |
|---|---|
| `homeassistant/device/tizenambilightzen_<id>/config` | discovery message for Home Assistant |
| `tizenambilightzen/<id>/availability` | `online` or `offline` |
| `tizenambilightzen/<id>/state` | all settings as one JSON object; `dim` lists those without effect now |
| `tizenambilightzen/<id>/status` | `text`, `paused`, `screen`, `source`, `rate` |
| `tizenambilightzen/<id>/set/<setting>` | send a value: `1` or `0` for switches, the number, or the text of a choice |
| `tizenambilightzen/<id>/set/paused` | `1` or `0` |

Retained commands are ignored, so that an old one is not carried out again with every connection.

## Security

MQTT 3.1.1 without encryption: someone who can record traffic in your network can read the broker password. The app opens no
port for it. Whoever may write to your broker can change the light settings, each checked against the same ranges as on the TV,
and nothing else.
