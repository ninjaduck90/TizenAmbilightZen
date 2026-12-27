# TizenAmbilightZen: Bauen und Einrichten (Mac)

Fork von [dulfer/TizenAmbilight](https://github.com/dulfer/TizenAmbilight) (mit Settings-App), das
wiederum auf dem Original [TizenAmbilight von Ritwick Verma](https://github.com/RitwickVerma/TizenAmbilight)
basiert. Diese Version von [ninjaduck90](https://github.com/ninjaduck90) ergänzt:

* **Seite „Streaming“ in der Settings-App:** Glättung für Netflix & Co., Ausreißer-Filter,
  Ruhe bei Standbildern (Deadband), Helligkeitsschub bei Schnitten an/aus.
* **Stile** für Streaming und HDMI / PS5 (Calm/Balanced/Lively/Responsive) und ein Farbstil.
* **Farbkorrektur** für Streifen mit starkem Grün (`whiteG`, `yellowFix`).
* **Testmuster** auf dem LED-Streifen (Seite „Tests“).
* YouTube, Jellyfin, Gaming (ganzes Bild) laufen über den Vollbild-Pfad.
* IP, Port, LED-Anzahl, LEDs pro Seite, Start und Richtung sind in der Settings-App änderbar.

## Warum dieser Fork?

Bei Netflix, Disney+ & Co. (DRM) liefert der Fernseher kein Bild, nur ein paar langsam gemessene
Farbpunkte. Damit war das Original bei uns **zu unruhig**: Flackern bei Standbildern, kurze Sprünge
durch einzelne Fehlmessungen, ruckelige Übergänge und ein Blitz bei Szenenwechseln. Dieser Fork filtert
Ausreißer (Median aus 3 Messungen), ignoriert kleines Messrauschen (Deadband), lässt jede Zone einzeln
und weich gleiten und schaltet den Blitz im Streaming-Modus ab. Alles ist auf der Seite „Streaming“ der
Settings-App einstellbar. Details im [README](README.md#what-tizenambilightzen-does-differently).

> **Hinweis:** Die Änderungen dieses Forks sind „vibecoded“, also mit KI-Unterstützung (Claude)
> entstanden und von ninjaduck90 auf dem eigenen Fernseher getestet. Nutzung auf eigenes Risiko.

## 0. Woher kommen die Einstellungen?

Beim **ersten Start** der App **TizenAmbilightZen Settings** auf dem Fernseher startet ein
**Einrichtungsassistent**. Er fragt der Reihe nach: IP-Adresse des WLED-Controllers, Anzahl der LEDs,
LEDs pro Seite, Startposition, Richtung und Streaming-Preset. Danach geht der Farbtest an (oben rot,
rechts grün, unten blau, links gelb). Alles ist später in der App änderbar und bleibt bei Updates
erhalten.

Ist das originale **TizenAmbilight** noch installiert und mit **demselben Zertifikatsprofil**
signiert, bietet die App stattdessen an, dessen Einstellungen zu **importieren** (auch später unter
*Support → Import from TizenAmbilight*). Reihenfolge dafür: Zen installieren, importieren, dann die
alten Apps deinstallieren.

**Optional, nur für den eigenen Build:** `TizenAmbilightZen/config.example.json` nach
`TizenAmbilightZen/config.json` kopieren und Werte eintragen. Diese Datei wird beim Bauen als Startwert
ins Paket gelegt, der Assistent entfällt dann, wenn die IP schon drinsteht. `config.json` wird nie
eingecheckt (steht in `.gitignore`), die Pakete aus den GitHub-Releases enthalten sie also nicht.
Beispiel für einen 68er-Streifen mit starkem Grün:

    {
      "wledIp": "192.168.1.50",
      "wledPort": 21324,
      "ledCount": 68, "ledsTop": 22, "ledsRight": 12, "ledsBottom": 22, "ledsLeft": 12,
      "mapOffset": 0, "mapReverse": 1,
      "ppiZones": 12, "ppiPreset": "1", "videoPreset": "0",
      "whiteG": 0.9, "yellowFix": 0.3
    }

## 1. Bauen (Terminal, im Repo-Ordner)

    dotnet msbuild TizenAmbilightZen/TizenAmbilightZen.csproj -restore -t:Rebuild -p:Configuration=Release
    dotnet msbuild TizenAmbilightZen.Settings/TizenAmbilightZen.Settings.csproj -restore -t:Rebuild -p:Configuration=Release

Ergebnis:
* `TizenAmbilightZen/bin/Release/tizen90/dev.ninjaduck90.TizenAmbilightZen-<version>.tpk`
* `TizenAmbilightZen.Settings/bin/Release/tizen90/dev.ninjaduck90.TizenAmbilightZenSettings-<version>.tpk`

Die Paket-IDs des Originals bleiben absichtlich gleich, damit ein bestehendes TizenAmbilight
aktualisiert werden kann.

## 2. Alte Version entfernen

TizenAmbilightZen hat eigene Paket-IDs (`dev.ninjaduck90.*`) und erscheint als eigene App. Die alten
Apps **TizenAmbilight** und **Ambilight Settings** müssen deshalb weg, sonst steuern zwei Dienste
gleichzeitig den Streifen. Wer die alten Einstellungen übernehmen will, installiert Zen zuerst
(Schritt 3), importiert sie beim ersten Start und deinstalliert erst dann die alten Apps.

Nach dem Deinstallieren den Fernseher **60 s vom Strom trennen**.

## 3. Beide Pakete installieren (signieren übernimmt Apps2Samsung)

Am einfachsten mit [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung): Die App signiert die
Pakete mit deinem Samsung-Zertifikat und installiert sie auf dem Fernseher.

1. Apps2Samsung öffnen und mit dem Fernseher verbinden (Entwicklermodus muss am TV an sein).
2. Die eigene Datei installieren und diese beiden Pakete nacheinander auswählen:
   * `TizenAmbilightZen/bin/Release/tizen90/dev.ninjaduck90.TizenAmbilightZen-<version>.tpk`
   * `TizenAmbilightZen.Settings/bin/Release/tizen90/dev.ninjaduck90.TizenAmbilightZenSettings-<version>.tpk`
3. Beide mit **demselben** Zertifikat/Profil installieren, sonst findet die Settings-App den Dienst nicht.

Danach den Fernseher **noch einmal 60 s vom Strom trennen**.

**Alternative mit Tizen Studio** (wer ein eigenes Zertifikatsprofil dort hat):

    export PATH="$PATH:$HOME/tizen-studio/tools:$HOME/tizen-studio/tools/ide/bin"
    sdb connect <TV-IP>

    cd TizenAmbilightZen/bin/Release/tizen90
    tizen package -t tpk -s <Profil> -- dev.ninjaduck90.TizenAmbilightZen-*.tpk
    tizen install -n <Dateiname>.tpk -t <Geraetename>

    cd ../../../../TizenAmbilightZen.Settings/bin/Release/tizen90
    tizen package -t tpk -s <Profil> -- dev.ninjaduck90.TizenAmbilightZenSettings-*.tpk
    tizen install -n <Dateiname>.tpk -t <Geraetename>

## 4. Einstellen

Auf dem Fernseher **TizenAmbilightZen Settings** öffnen. Beim ersten Mal läuft der
Einrichtungsassistent (siehe Schritt 0). Danach:
* **LED Strip:** LEDs pro Seite, Start Position, Direction, Edge Colour Test
* **Streaming → Style:** Calm / Balanced / Lively / Responsive / Custom (für Netflix und andere geschützte Apps)
* **HDMI / PS5 → Style:** dieselben Stile (für YouTube, Jellyfin, HDMI und Spiele)
* **Colours → Colour Style:** Natural / Vivid / Intense / Custom
* **Show Advanced Settings** zeigt die Einzelwerte. Sind sie grau, steht daneben der Grund, zum Beispiel „Set by Colour
  Style: Natural“. Mit *Custom* werden sie frei.
* **Streaming (bei Custom):** Streaming Smoothness 0.12 (kleiner = ruhiger), Scene Cut Threshold 60, Ignore Single Glitches an,
  Still Picture Calm 3–6, Flash on Scene Cuts aus

## 5. Web-Panel (optional)

In der Settings-App auf der Seite **Web Panel** einschalten. Unter **Address** steht die Adresse für den
Browser am Handy oder PC im selben Netz, unter **PIN** die sechsstellige PIN (beim ersten Einschalten
zufällig, änderbar). Dort lassen sich fast alle Einstellungen ändern und Testmuster starten. Standardmäßig ist
das Panel aus, dann ist kein Port offen. Die Verbindung ist unverschlüsselt: den Port nie im Router
freigeben und eine PIN nehmen, die sonst nirgends benutzt wird.

## 6. Home Assistant (optional)

Damit kann Home Assistant das Ambilight an- und ausschalten, pausieren und den Status abfragen. YAML-Kenntnisse sind
nicht nötig, nur genaues Kopieren. Die beiden Blöcke zum Kopieren stehen in
[docs/home-assistant.md](docs/home-assistant.md). Menünamen wie in Home Assistant 2026.12.

1. **Am TV:** In der Settings-App auf der Seite **Home Assistant** die **Local API** und auf der Seite **Web Panel** das Web-Panel
   einschalten.
2. **Am PC:** Das Web-Panel im Browser öffnen, Seite **Home Assistant**. Dort stehen der **Token** und die Adresse des TVs. Im
   Router dem TV eine feste IP-Adresse geben.
3. **Dateien öffnen:** In Home Assistant unter *Einstellungen → Apps → App installieren* den **File editor** installieren, starten und
   öffnen.
4. **`secrets.yaml`:** Diese Zeile ergänzen, mit dem eigenen Token. Das Wort `Bearer`, das Leerzeichen und die
   Anführungszeichen bleiben stehen: `tv_ambilight_auth: "Bearer DEIN_TOKEN"`
5. **`configuration.yaml`:** Den [Block aus Abschnitt 2.3](docs/home-assistant.md#23-the-switches-go-into-configurationyaml) ans Ende
   setzen und `192.168.1.20` an allen fünf Stellen durch die IP-Adresse des TVs ersetzen. Die Leerzeichen am Zeilenanfang nicht
   ändern. Gibt es schon einen Abschnitt `switch:` oder `rest:`, die Einträge dort ergänzen, das Wort darf nur einmal
   vorkommen, sonst übergeht Home Assistant stillschweigend einen der beiden Abschnitte.
6. **Prüfen und neu starten:** *Einstellungen → Werkzeuge → YAML → Konfiguration prüfen*, dann *Neu starten*.
7. **Ausprobieren:** Unter *Einstellungen → Geräte & Dienste → Entitäten* nach `TV Ambilight` suchen. **TV Ambilight** schaltet an und aus,
   **TV Ambilight Pause** hält das Licht nur vorübergehend an, bis die Pause endet oder die App neu startet.

Ein Beispiel für einen gemeinsamen Streifen mit Hyperion, alle Befehle und Hilfe bei Fehlern stehen ebenfalls in der
[englischen Anleitung](docs/home-assistant.md).

## 7. Alle Einstellungen in Home Assistant per MQTT (optional)

Mit MQTT erscheint der TV in Home Assistant von selbst, mit einem Regler für jede Licht-Einstellung und ohne YAML. Nötig ist ein
MQTT-Broker, zum Beispiel die App *Mosquitto broker* in Home Assistant.

1. **Benutzer für den TV:** In Home Assistant unter *Einstellungen → Personen → Benutzer* einen eigenen Benutzer anlegen, zum Beispiel
   `ambilight`, mit einem Passwort, das sonst nirgends benutzt wird.
2. **Web-Panel öffnen** (siehe Abschnitt 5), dort die Seite **MQTT**. Es geht auch am TV auf der Seite **MQTT**, das Tippen ist im Browser nur bequemer.
3. **Broker Address** (bei Mosquitto die IP-Adresse von Home Assistant), **User Name** und **Password** eintragen, jeweils *Save*.
4. **MQTT** einschalten. Nach ein paar Sekunden steht bei **Connection** `Connected.`, sonst der Grund.
5. In Home Assistant unter *Einstellungen → Geräte & Dienste → MQTT* das Gerät **TV AmbilightZen** öffnen.

Mehr dazu in der [englischen Anleitung](docs/mqtt.md).

Was alle Stile und Einstellungen genau tun, steht (englisch) im
[Settings guide](docs/settings-guide.md).

## Lizenz und Credits

MIT, siehe [LICENSE](LICENSE). Der Copyright-Hinweis des Originals (Ritwick Verma) bleibt erhalten.
Credits im Detail: [README.md](README.md#credits).
