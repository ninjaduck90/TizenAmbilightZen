# Home Assistant and other automations

The service on the TV can offer a small HTTP API in your home network. With it Home Assistant, or any script, can

- switch the ambilight **on and off**,
- **pause** it for a while, so that another source such as Hyperion can use the same WLED strip,
- **read its status**.

To change **every setting** from Home Assistant, use [MQTT](mqtt.md) instead or as well.

It is off by default. It needs version 1.4.0 or later of **both** apps on the TV.

You need about ten minutes. What you do: switch the API on at the TV, copy one password (the *token*), paste two
pieces of text into Home Assistant, restart it. You do not need to know YAML, only to copy exactly.

## 1. On the TV

1. Open **TizenAmbilightZen Settings**, go to the page **Home Assistant** and turn on **Local API**.
2. Go to the page **Web Panel** and turn it on too. You only need it to copy the token; you can turn it off again afterwards.
3. On a PC, type the address from the *Web Panel* page into a browser, for example `http://192.168.1.20:8790`,
   and enter the PIN shown on the TV.
4. In the browser, open the page **Home Assistant**. Keep it open, you need two things from it:
   - the **Token**, 32 letters and digits,
   - the IP address of the TV, the four numbers in the **Address** row, for example `192.168.1.20`.
5. In your router, make sure the TV always gets this same IP address (often called *fixed IP*, *static lease* or *DHCP
   reservation*). Otherwise the connection breaks when the address changes.

## 2. Paste into Home Assistant

The names below are those of Home Assistant 2026.12. In versions before 2026.2, *Apps* are called *Add-ons* and *Tools*
are called *Developer tools*, in the side bar.

### 2.1 Open the configuration files

You need two files, `secrets.yaml` and `configuration.yaml`. The easiest way is the app **File editor**: *Settings → Apps →
Install app*, search for *File editor*, install and start it, then *Open Web UI*. The folder symbol at the top left lists the
files. If you run Home Assistant as a plain container there are no apps; edit the two files in your configuration
folder with any text editor.

### 2.2 The token goes into `secrets.yaml`

Add this as a new line at the end, with your token in place of `YOUR_TOKEN`:

```yaml
tv_ambilight_auth: "Bearer YOUR_TOKEN"
```

The word `Bearer`, the space after it and both quotation marks must stay. It then looks like
`tv_ambilight_auth: "Bearer 0a1b2c..."`. Save the file.

### 2.3 The switches go into `configuration.yaml`

1. Look whether the file already has a line that starts with `switch:` or `rest:` at the very left.
   - **No** (the usual case): paste the whole block below at the end of the file.
   - **Yes:** each of these words may appear only once. Otherwise Home Assistant silently ignores one of the two sections, and your old
     switches are gone. See [the file already has `switch:` or `rest:`](#the-file-already-has-switch-or-rest).
2. Replace `192.168.1.20` with the IP address of your TV, in **all five** places.
3. Leave the spaces at the start of the lines as they are, they have a meaning. Save the file.

<!-- ha-config-begin -->
```yaml
switch:
  - platform: rest
    name: TV Ambilight
    unique_id: tv_ambilight
    resource: http://192.168.1.20:8790/api/ambilight
    state_resource: http://192.168.1.20:8790/api/status
    headers:
      Authorization: !secret tv_ambilight_auth
      Content-Type: application/json
    body_on: '{"enabled": true}'
    body_off: '{"enabled": false}'
    is_on_template: "{{ value_json.outputEnabled }}"

  - platform: rest
    name: TV Ambilight Pause
    unique_id: tv_ambilight_pause
    resource: http://192.168.1.20:8790/api/capture
    state_resource: http://192.168.1.20:8790/api/status
    headers:
      Authorization: !secret tv_ambilight_auth
      Content-Type: application/json
    body_on: '{"paused": true}'
    body_off: '{"paused": false}'
    is_on_template: "{{ value_json.capturePaused }}"

rest:
  - resource: http://192.168.1.20:8790/api/status
    headers:
      Authorization: !secret tv_ambilight_auth
    scan_interval: 30
    sensor:
      - name: TV Ambilight Screen
        unique_id: tv_ambilight_screen
        value_template: "{{ value_json.powerState }}"
      - name: TV Ambilight Updates
        unique_id: tv_ambilight_updates
        value_template: "{{ value_json.sendRate | default(0, true) }}"
        unit_of_measurement: "/s"
```
<!-- ha-config-end -->

### 2.4 Check and restart

1. *Settings → Tools → YAML → Check configuration*. If it reports an error, look at the line it names; usually spaces were
   lost while copying. Do not restart before the check is fine.
2. *Restart* on the same page.

### 2.5 See if it works

*Settings → Devices & services → Entities*, search for `TV Ambilight`. You should see:

| Entity | What it does |
|---|---|
| **TV Ambilight** | switches the ambilight on and off |
| **TV Ambilight Pause** | on = the ambilight is paused, off = it runs |
| **TV Ambilight Screen** | `on`, `standby` or `unknown` |
| **TV Ambilight Updates** | packets per second to WLED; 0 while off or paused |

Play something on the TV and switch **TV Ambilight** off and on: the light follows within about two seconds. The entities can
be put on any dashboard and used in automations like every other switch. If something is missing, see
[If it does not work](#if-it-does-not-work).

### The file already has `switch:` or `rest:`

Do not paste the word a second time. Copy only the lines below it and put them below the entries you already have, with the same
number of spaces in front of each `-`. With an existing switch it looks like this:

```yaml
switch:
  - platform: something_you_already_had
    name: My old switch

  - platform: rest
    name: TV Ambilight
    # ... the rest of this entry, then the entry "TV Ambilight Pause"
```

If the line is `switch: !include switches.yaml`, the entries belong in that file (`switches.yaml`), there without the two spaces
at the start of every line.

## Off or pause?

| | Off (`TV Ambilight`) | Pause (`TV Ambilight Pause`) |
|---|---|---|
| Same as | the *Ambilight* switch in the Settings app | nothing in the Settings app |
| Stored | yes, stays off after the TV restarts | no, a restart of the service ends it |
| Use it for | "no light today" | "someone else has the strip right now" |

Both stop sending to WLED and stop measuring the picture, also while the TV is in standby. The strip is free about
a second later: WLED then shows the other source, or its own light. If you want it dark instead, switch the strip off in WLED.
Both work on their own: the light is on only when *TV Ambilight* is on **and** the pause is off.

## Example: sharing the strip with Hyperion

WLED shows whichever packet came last, so two sources sending at once flicker. This automation pauses the TV
while a player that Hyperion captures is playing, and lets it continue afterwards.

1. *Settings → Automations & scenes → Create automation → Create new automation*.
2. Three dots at the top right → *Edit in YAML*. Delete what is there and paste this.
3. Replace `media_player.shield` with your own player, in **both** places, and save.

<!-- ha-automation-begin -->
```yaml
alias: Strip belongs to Hyperion while the Shield plays
mode: queued
triggers:
  - trigger: homeassistant
    event: start
  - trigger: state
    entity_id: media_player.shield
    to: ~
  - trigger: state                      # a restart of the TV service ends the pause
    entity_id: switch.tv_ambilight_pause
    to: "off"
actions:
  - action: "switch.turn_{{ 'on' if is_state('media_player.shield', 'playing') else 'off' }}"
    target:
      entity_id: switch.tv_ambilight_pause
```
<!-- ha-automation-end -->

If the TV service restarts meanwhile, Home Assistant notices with its next query, after up to 30 seconds.

In `automations.yaml` instead of the editor, put `- ` in front of the first line and two spaces in front of all others.

Hyperion must stop sending when the Shield is not playing, or the two meet again; that is set in Hyperion.

## The API, for scripts and other systems

Every request needs the header `Authorization: Bearer <token>`. Answers are JSON.

| Request | Body | Effect |
|---|---|---|
| `GET /api/status` | | the status below |
| `POST /api/ambilight` | `{"enabled": true}` or `{"enabled": false}` | switches the ambilight; stored |
| `POST /api/capture` | `{"paused": true}` or `{"paused": false}` | pauses or resumes; not stored |

Both `POST` requests answer with the new status. Sending the same value again does no harm. The light follows
within about two seconds.

Test it from a terminal on a PC in the same network, with your own address and token:

```bash
curl -H "Authorization: Bearer YOUR_TOKEN" http://192.168.1.20:8790/api/status
curl -X POST -H "Authorization: Bearer YOUR_TOKEN" -d '{"enabled": false}' http://192.168.1.20:8790/api/ambilight
```

The answer to both looks like this:

```json
{"outputEnabled":true,"capturePaused":false,"wledConfigured":true,"powerState":"on","version":"v1.4.0","sendRate":25.0,"backend":"video_plane"}
```

| Status field | Meaning |
|---|---|
| `outputEnabled` | the *Ambilight* switch |
| `capturePaused` | paused through this API (or the `controlUrl` channel) |
| `wledConfigured` | a WLED address is set |
| `powerState` | `on`, `standby` or `unknown` |
| `version` | version of the service |
| `sendRate` | packets per second to WLED, averaged since the last request; `null` on the first one |
| `backend` | where the colours come from: `video_plane` (whole picture), `ppi(auto)` or `ppi(forced)` (measuring points); `null` while off or paused |

| Code | Meaning |
|---|---|
| 400 | the body is not one of those above |
| 401 | token missing or wrong, or the API is off while the Web Panel is on |
| 404 | unknown address |
| 405 | `GET` and `POST` mixed up |
| 500 | the TV could not store the setting; the answer says why |

## If it does not work

Quick test: open `http://192.168.1.20:8790/api/status` (your TV's address) in a browser on a PC.

| You see | It means |
|---|---|
| `Missing or wrong token` or `Log in first` | the TV is reachable; the browser just has no token. If it says `Log in first`, *Local API* is off |
| no answer | *Local API* is off, the address is wrong, the TV has no network, or the PC is in another (guest) network. Only private IPv4 addresses are answered |

| In Home Assistant | Try this |
|---|---|
| None of the entities exist | was Home Assistant restarted? Is the block in `configuration.yaml` saved? Otherwise it cannot reach the TV: *Settings → System → Logs*, search for `8790`. Is the IP address right in all five places, is the TV on? It tries again by itself |
| The sensors exist, the two switches do not | wrong token; the log says `401`. Compare the token in `secrets.yaml` with the one in the Web Panel. `Bearer ` must be in front. After *New Token* on the TV the old one is invalid. Correct it and restart Home Assistant |
| Other switches or REST sensors disappeared | `switch:` or `rest:` is in the file twice, see [above](#the-file-already-has-switch-or-rest) |
| `Secret tv_ambilight_auth not defined` | the line is missing in `secrets.yaml` or its name is spelled differently |
| **TV Ambilight** is on but there is no light | is **TV Ambilight Pause** on? What does the *Status* row in the Settings app say? |
| Everything is *unavailable* while the TV is off | the TV decides whether its network stays on in standby. On the S90H the port still answered with the screen off (not tested over many hours); other TVs may cut it. It comes back with the TV |

## Security

The connection is plain HTTP: someone who can record traffic in your network can read the token. With it they can switch and
pause the light and read its status, nothing else; it does not open the Web Panel or any other setting. Never forward
the port in your router. The port is 8790 and is shared with the Web Panel (`webPort` in `config.json`). More in
[SECURITY.md](../SECURITY.md).
