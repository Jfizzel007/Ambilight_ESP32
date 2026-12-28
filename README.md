# Ambilight

Selbst gebautes Ambilight für den PC-Monitor: LEDs hinter dem Bildschirm leuchten in den Farben des Bildrands. Dazu gehören eine schlanke Windows-App in C# und eine eigene Firmware für den ESP32.

![Monitor mit Farbkreis, die Wand dahinter leuchtet in den Farben des Bildrands](doku/Ambilight.jpg)

> **Stand:** Läuft mit den echten LEDs. Am vorderen USB-Anschluss des PCs stockte die Verbindung gelegentlich, hinten am Mainboard trat das im ersten Test nicht mehr auf. Der Langzeittest läuft noch.

## Warum selbst gebaut?

Mein erstes Ambilight lief mit einem Arduino Nano und fertiger Software. Es schaffte höchstens etwa 30 Bilder pro Sekunde und hinkte schnellen Szenen sichtbar hinterher. Die neue Version soll:

- mit den 120 Bildern pro Sekunde meines Monitors mithalten,
- den PC kaum belasten,
- komplett lokal bleiben: keine Kamera, keine Aufnahme, kein Netzwerk.

## So funktioniert es

```mermaid
flowchart LR
    A[Windows zeigt<br>ein neues Bild] --> B[Grafikkarte verkleinert es<br>auf 160 x 90 Punkte]
    B --> C[App berechnet<br>eine Farbe je LED]
    C -->|USB, 921600 Baud| D[ESP32 prüft das Paket<br>und begrenzt den Strom]
    D --> E[LED-Streifen]
```

- **Passt sich dem Monitor an:** Die App rechnet, sobald Windows ein neues Bild zeigt. Sie folgt damit von selbst der Bildrate des Monitors, einstellen muss man nichts. Nach oben begrenzt die USB-Verbindung: Mit 130 LEDs schafft sie etwa 135 Bilder pro Sekunde, bei schnelleren Monitoren entfallen einzelne Bilder.
- **Verkleinern auf der Grafikkarte:** Nur ein winziges Bild gelangt in den Arbeitsspeicher. Das spart Rechenzeit, und es wird nichts gespeichert.
- **Licht richtig mitteln:** Die Farben werden als Lichtmenge gemittelt, nicht als Zahlenwerte. Sonst wirken Mischfarben zu dunkel.
- **Immer das neueste Bild:** Es ist nur ein Bild unterwegs. Ist die Leitung kurz langsamer, entfallen alte Bilder, statt sich aufzustauen.
- **Glättung mit Ausnahme:** Kleine Änderungen werden geglättet, harte Schnitte gehen fast sofort durch.
- **Schwarze Balken:** Bei Kinofilmen nimmt die App die Farben vom Bildrand statt aus dem Balken.
- **Schutz fürs Netzteil:** Die Firmware senkt die Helligkeit, bevor der Streifen mehr als 2,5 A zieht.

Die App braucht außer .NET keine weiteren Pakete, die Firmware nur das ESP32-Paket von Espressif.

## Messwerte

Gemessen mit einem Monitor mit 2560 x 1440 Punkten und 120 Hz, Ryzen 7 7800X3D und RTX 4070 Ti SUPER.

| Messung | Ergebnis |
|---|---|
| Gelesene Bilder | 120 pro Sekunde |
| Von der Anzeige bis zu den fertigen LED-Farben | 0,7 ms (Median) |
| USB-Verbindung allein, 130 LEDs | 135 Bilder pro Sekunde |
| Vom Absenden bis zur Bestätigung des ESP32 | 7,4 ms (Median) |
| Last der App | CPU etwa 1 bis 2,5 %, Grafikkarte etwa 0,6 % |
| Von der Anzeige bis zur Ausgabe am ESP32, ganze Kette | 9 bis 10 ms (Median), 95 % unter 16 ms, in zwei Messungen von je 30 Sekunden kein Bild verloren |

Dazu kommen rechnerisch rund 4 ms, bis der Streifen alle 130 LEDs übernommen hat.

## Entwickelt mit KI

Das Projekt ist in Zusammenarbeit mit Claude Code von Anthropic entstanden.

- **Mein Teil:** Idee und Anforderungen, Aufbau und Löten der Hardware, alle Entscheidungen und die Tests am Gerät.
- **Teil der KI:** Code für App und Firmware, Mess- und Testskripte, Pläne und Dokumentation.

**Ein Beispiel aus der Fehlersuche:** Die USB-Verbindung brach zeitweise von 135 auf etwa 15 Bilder pro Sekunde ein. Die KI verdächtigte zuerst das 5 Meter lange USB-Kabel, aber der Fehler blieb auch ohne die Verlängerung. Mit einer eigens geschriebenen Live-Anzeige für die Leitungsqualität fand ich dann eine Ursache: Sobald ich eine lockere Lötstelle am LED-Streifen andrückte, lief die Verbindung stabil. Die letzten kurzen Aussetzer verschwanden im Test, als der ESP32 vom vorderen an einen hinteren USB-Anschluss des PCs kam.

## Nachbauen

**Teile:** ESP32 Dev Kit C V2 (USB-Chip CP2102), WS2812B-Streifen mit 60 LEDs pro Meter, Netzteil 5 V / 3 A mit passender Buchse, Schraubklemme, Draht und Lötkolben.

### 1. LED-Streifen befestigen und verlöten

![LED-Streifen am Monitor](doku/LED-Streifen.png)

### 2. Anschließen

![Anschlussplan](doku/Anschlussplan.png)

> **Achtung:** Beim Löten und Anschließen Netzteil und USB abziehen. Das Stromlimit `CURRENT_LIMIT_MA` in der Firmware muss unter dem liegen, was das Netzteil liefert. 130 LEDs in vollem Weiß könnten sonst fast 8 A ziehen.

### 3. Firmware aufspielen

Benötigt werden der Windows-Treiber für den USB-Chip (CP210x, bei mir kam er über Windows Update), die [Arduino CLI](https://arduino.github.io/arduino-cli/) und das ESP32-Paket:

```powershell
arduino-cli config init
arduino-cli config add board_manager.additional_urls https://espressif.github.io/arduino-esp32/package_esp32_index.json
arduino-cli core update-index
arduino-cli core install esp32:esp32@3.3.13
powershell -ExecutionPolicy Bypass -File tools\flash.ps1
```

Wenn das Skript wartet: BOOT gedrückt halten, kurz RST drücken, BOOT loslassen.

### 4. App bauen und starten

Benötigt wird das [.NET SDK 10](https://dotnet.microsoft.com/download) unter Windows:

```powershell
dotnet publish app\Ambilight -c Release -o programm
programm\Ambilight.exe
```

Die App ist nicht signiert. Ist „Smart App Control“ in Windows 11 eingeschaltet, blockiert Windows den Start.

### 5. Einstellen

![Fenster der App mit Vorschau in Beispielfarben](doku/App.png)

In der App den Monitor, die LEDs pro Seite, die Ecke der ersten LED und die Laufrichtung wählen. „Ecken testen“ färbt jede Seite anders, so sieht man sofort, ob alles stimmt.

Die Bildrate richtet sich automatisch nach dem Monitor. Wer den PC weiter entlasten möchte, setzt den Haken bei „Bildrate begrenzen“ und wählt selbst einen Wert zwischen 10 und 240 Bildern pro Sekunde.

## Prüfen und messen

```powershell
# Farbberechnung und LED-Anordnung, ohne Hardware
dotnet run --project tests\Farbtest

# USB-Verbindung live beobachten (die App vorher beenden)
powershell -ExecutionPolicy Bypass -File tools\led-test.ps1 -Modus Leitung -Sekunden 300

# App 10 Sekunden ohne Fenster messen
programm\Ambilight.exe --messen 10 messung.txt
```

Bei jedem Push baut GitHub außerdem App und Firmware und führt den Farbtest aus.

## Aufbau des Projekts

| Ordner | Inhalt |
|---|---|
| `app/Ambilight` | Windows-App (C#, .NET 10, Windows Forms) |
| `firmware/ambilight_esp32` | Firmware für den ESP32 |
| `tests/Farbtest` | Tests für Farbberechnung und LED-Anordnung |
| `tools` | Skripte zum Aufspielen und Messen |
| `doku` | Pläne und Bilder |

## Lizenz

Der Code steht unter der [MIT-Lizenz](LICENSE).
