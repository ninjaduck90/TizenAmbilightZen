# TizenAmbilightZen: Bauen und Einrichten (Mac)

Fork von [dulfer/TizenAmbilight](https://github.com/dulfer/TizenAmbilight) (mit Settings-App), das
wiederum auf dem Original [TizenAmbilight von Ritwick Verma](https://github.com/RitwickVerma/TizenAmbilight)
basiert. Diese Version von [ninjaduck90](https://github.com/ninjaduck90) ergänzt:

* **Seite „Streaming“ in der Settings-App:** Glättung für Netflix & Co., Ausreißer-Filter,
  Ruhe bei Standbildern (Deadband), Helligkeitsschub bei Schnitten an/aus.
* **Presets** für Streaming, Bild (Film/Standard/Gaming) und Farbstil.
* **Farbkorrektur** für Streifen mit starkem Grün (`whiteG`, `yellowFix`).
* **Smoothing Test** (Testmuster auf dem LED-Streifen).
* YouTube, Jellyfin, Gaming (ganzes Bild) laufen über den Vollbild-Pfad.
* IP, Port, LED-Anzahl, LEDs pro Seite, Start und Richtung sind in der Settings-App änderbar.

## Warum dieser Fork?

Bei Netflix, Disney+ & Co. (DRM) liefert der Fernseher kein Bild, nur ein paar langsam gemessene
Farbpunkte. Damit war das Original bei uns **zu unruhig**: Flackern bei Standbildern, kurze Sprünge
durch einzelne Fehlmessungen, ruckelige Übergänge und ein Blitz bei Szenenwechseln. Dieser Fork filtert
Ausreißer (Median aus 3 Messungen), ignoriert kleines Messrauschen (Deadband), lässt jede Zone einzeln
und weich gleiten und schaltet den Blitz im Streaming-Modus ab. Alles ist auf der Seite „Streaming“ der
Settings-App einstellbar. Details im [README](README.md#why-this-fork).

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
* **LED Layout:** LEDs pro Seite, Start, Direction, Edge Colour Test
* **Streaming → Streaming Preset:** Calm / Balanced / Lively / Responsive / Custom (Custom = Einzelwerte darunter)
* **Picture → Video Preset:** Film / Standard / Gaming / Custom (für YouTube, Jellyfin, Spiele)
* **Streaming (bei Custom):** Streaming Smoothness 0.12 (kleiner = ruhiger), Scene Cut Threshold 60, Ignore Single Glitches an,
  Still Picture Calm 3–6, Flash on Scene Cuts aus

Was alle Profile, Presets und Einstellungen genau tun, steht (englisch) im
[Settings guide](docs/settings-guide.md).

## Lizenz und Credits

MIT, siehe [LICENSE](LICENSE). Der Copyright-Hinweis des Originals (Ritwick Verma) bleibt erhalten.
Credits im Detail: [README.md](README.md#credits).
