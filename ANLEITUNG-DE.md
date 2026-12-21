# TizenAmbilightZen: Bauen und Einrichten (Mac)

Fork von [dulfer/TizenAmbilight](https://github.com/dulfer/TizenAmbilight) (mit Settings-App), das
wiederum auf dem Original [TizenAmbilight von Ritwick Verma](https://github.com/RitwickVerma/TizenAmbilight)
basiert. Diese Version von [ninjaduck90](https://github.com/ninjaduck90) ergänzt:

* **Seite „Streaming“ in der Settings-App:** Glättung für Netflix & Co., Ausreißer-Filter,
  Ruhe bei Standbildern (Deadband), Helligkeitsschub bei Schnitten an/aus.
* **Presets** für Streaming, Bild (Film/Standard/Gaming) und Farbstil.
* **Farbkorrektur** für Streifen mit starkem Grün (`whiteG`, `yellowFix`).
* **Glättungs-Test** mit Testmustern auf dem LED-Streifen.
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

## 0. Eigene Startwerte

`TizenAmbilight/config.example.json` nach `TizenAmbilight/config.json` kopieren und mindestens
`wledIp` und `ledCount` eintragen. `config.json` wird nicht eingecheckt (steht in `.gitignore`).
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

    dotnet msbuild TizenAmbilight/TizenAmbilight.csproj -restore -t:Rebuild -p:Configuration=Release
    dotnet msbuild TizenAmbilight.Settings/TizenAmbilight.Settings.csproj -restore -t:Rebuild -p:Configuration=Release

Ergebnis:
* `TizenAmbilight/bin/Release/tizen90/dev.ninjaduck90.TizenAmbilightZen-<version>.tpk`
* `TizenAmbilight.Settings/bin/Release/tizen90/dev.ninjaduck90.TizenAmbilightZenSettings-<version>.tpk`

Die Paket-IDs des Originals bleiben absichtlich gleich, damit ein bestehendes TizenAmbilight
aktualisiert werden kann.

## 2. Alte Version entfernen

TizenAmbilightZen hat eigene Paket-IDs (`dev.ninjaduck90.*`) und erscheint als eigene App. Deshalb
auf dem Fernseher **beide** alten Apps deinstallieren, falls vorhanden: **TizenAmbilight** und
**Ambilight Settings**. Sonst steuern zwei Dienste gleichzeitig den Streifen. Einstellungen aus der
alten Settings-App werden nicht übernommen; deine Startwerte kommen aus der `config.json`.

Danach den Fernseher **60 s vom Strom trennen**.

## 3. Beide Pakete mit DEMSELBEN Profil signieren und installieren

    export PATH="$PATH:$HOME/tizen-studio/tools:$HOME/tizen-studio/tools/ide/bin"
    sdb connect <TV-IP>
    sdb devices

    cd TizenAmbilight/bin/Release/tizen90
    tizen package -t tpk -s <Profil> -- dev.ninjaduck90.TizenAmbilightZen-*.tpk
    tizen install -n <Dateiname>.tpk -t <Geraetename>

    cd ../../../../TizenAmbilight.Settings/bin/Release/tizen90
    tizen package -t tpk -s <Profil> -- dev.ninjaduck90.TizenAmbilightZenSettings-*.tpk
    tizen install -n <Dateiname>.tpk -t <Geraetename>

Danach den Fernseher **noch einmal 60 s vom Strom trennen**.

## 4. Einstellen

Auf dem Fernseher **TizenAmbilightZen Settings** öffnen:
* **LED Layout:** LEDs pro Seite, Start, Direction, Edge Colour Test
* **Streaming → Streaming Preset:** Calm / Balanced / Lively / Responsive / Custom (Custom = Einzelwerte darunter)
* **Picture → Video Preset:** Film / Standard / Gaming / Custom (für YouTube, Jellyfin, Spiele)
* **Streaming (bei Custom):** Streaming Smoothness 0.12 (kleiner = ruhiger), Scene Cut Threshold 60, Ignore Single Glitches an,
  Still Picture Calm 3–6, Flash on Scene Cuts aus

## Lizenz und Credits

MIT, siehe [LICENSE](LICENSE). Der Copyright-Hinweis des Originals (Ritwick Verma) bleibt erhalten.
Credits im Detail: [README.md](README.md#credits).
