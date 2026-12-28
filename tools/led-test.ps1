<#
  Testwerkzeug fuer den Ambilight-ESP32.

  Verbindung pruefen (LEDs bleiben dunkel):
    powershell -ExecutionPolicy Bypass -File tools\led-test.ps1 -Modus Verbindung

  Seiten und Ecken einfaerben (von vorne gesehen: oben rot, links gruen, unten blau, rechts gelb,
  die erste LED jeder Seite weiss):
    powershell -ExecutionPolicy Bypass -File tools\led-test.ps1 -Modus Ecken -Sekunden 30

  Live-Anzeige der USB-Leitung, waehrend man Netzteil, Kabel oder Anschluss wechselt (Ende mit Strg+C).
  Die LEDs zeigen dabei dieselben Farben wie bei "Ecken":
    powershell -ExecutionPolicy Bypass -File tools\led-test.ps1 -Modus Leitung -Sekunden 300
#>
param(
  [ValidateSet('Verbindung', 'Ecken', 'Leitung')] [string] $Modus = 'Verbindung',
  [string] $Port = '',
  [int] $Oben = 41,
  [int] $Links = 24,
  [int] $Unten = 41,
  [int] $Rechts = 24,
  [ValidateRange(1, 80)] [int] $Helligkeit = 40,
  [ValidateRange(1, 3600)] [int] $Sekunden = 10
)
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO.Ports;
using System.Text;
using System.Threading;

public sealed class AmbiLink : IDisposable {
  readonly SerialPort port;
  byte seq;

  public AmbiLink(string name) {
    port = new SerialPort(name, 921600, Parity.None, 8, StopBits.One);
    port.DtrEnable = false;   // beide aus, sonst startet das Board neu oder bleibt im Reset
    port.RtsEnable = false;
    port.ReadTimeout = 500;
    port.WriteTimeout = 1000;
    port.Open();
  }

  static ushort Crc(byte[] data, int start, int end) {
    int crc = 0xFFFF;
    for (int i = start; i < end; i++) {
      crc ^= data[i] << 8;
      for (int bit = 0; bit < 8; bit++) crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
    }
    return (ushort)crc;
  }

  byte[] Packet(byte type, byte[] payload) {
    byte[] p = new byte[payload.Length + 8];
    p[0] = 0xA5; p[1] = 0x5A; p[2] = type; p[3] = ++seq;
    p[4] = (byte)payload.Length; p[5] = (byte)(payload.Length >> 8);
    Buffer.BlockCopy(payload, 0, p, 6, payload.Length);
    ushort crc = Crc(p, 2, 6 + payload.Length);
    p[p.Length - 2] = (byte)crc; p[p.Length - 1] = (byte)(crc >> 8);
    return p;
  }

  // Firmware 1: Eine Antwort von genau 64 Byte haelt Windows zurueck, bis weitere Daten kommen.
  // Deshalb folgt beim zweiten Versuch ein dunkles Bild, dessen Bestaetigung die Antwort nachschiebt.
  public string Info() { return AskInfo(false) ?? AskInfo(true); }

  string AskInfo(bool push) {
    port.DiscardInBuffer();
    byte[] p = Packet(2, new byte[0]);
    port.Write(p, 0, p.Length);
    if (push) { p = Packet(1, new byte[3]); port.Write(p, 0, p.Length); }
    StringBuilder text = new StringBuilder();
    try {
      while (true) {
        int b = port.ReadByte();
        if (b == '\n') { if (text.ToString().StartsWith("AMBI")) return text.ToString().Trim(); text.Length = 0; }
        else if (b >= 32 && b < 127) text.Append((char)b);
      }
    } catch (TimeoutException) { return null; }
  }

  // Schickt ein Bild und wartet auf die Bestaetigung. Ergebnis in ms, negativ = keine Antwort.
  public double Send(byte[] rgb) {
    byte[] p = Packet(1, rgb);
    Stopwatch watch = Stopwatch.StartNew();
    try {
      port.Write(p, 0, p.Length);
      int state = 0;
      while (true) {
        int b = port.ReadByte();
        if (state == 0) state = b == 0xA5 ? 1 : 0;
        else if (state == 1) state = b == 0x4B ? 2 : 0;
        else if (state == 2) { if (b != seq) { state = 0; continue; } state = 3; }
        else return watch.Elapsed.TotalMilliseconds;
      }
    } catch (TimeoutException) { return -1; }
  }

  // Schickt eine Sekunde lang Bilder. Ergebnis: angekommen, verloren, mittlere Laufzeit in ms.
  public double[] OneSecond(byte[] rgb) {
    System.Collections.Generic.List<double> times = new System.Collections.Generic.List<double>();
    int lost = 0;
    port.ReadTimeout = 150;
    Stopwatch watch = Stopwatch.StartNew();
    while (watch.ElapsedMilliseconds < 1000) {
      double ms = Send(rgb);
      if (ms < 0) lost++; else times.Add(ms);
    }
    port.ReadTimeout = 500;
    times.Sort();
    return new double[] { times.Count, lost, times.Count > 0 ? times[times.Count / 2] : 0 };
  }

  public string Measure(int leds, int seconds) {
    byte[] dark = new byte[leds * 3];
    int count = 0, lost = 0;
    System.Collections.Generic.List<double> times = new System.Collections.Generic.List<double>();
    Stopwatch watch = Stopwatch.StartNew();
    while (watch.Elapsed.TotalSeconds < seconds) {
      double ms = Send(dark);
      count++;
      if (ms < 0) lost++; else times.Add(ms);
    }
    double total = watch.Elapsed.TotalSeconds;
    if (times.Count == 0) return "Keine Antwort auf " + count + " Bilder";
    times.Sort();
    return string.Format("{0} Bilder in {1:F1} s = {2:F0} Bilder/s, ohne Antwort: {3}, Laufzeit Mitte {4:F1} ms, 99% unter {5:F1} ms, max {6:F1} ms",
      count, total, count / total, lost, times[times.Count / 2], times[(int)(times.Count * 0.99)], times[times.Count - 1]);
  }

  public void Dispose() { port.Dispose(); }
}
'@

function Find-Esp {
  $device = Get-CimInstance Win32_PnPEntity | Where-Object { $_.DeviceID -match 'VID_10C4&PID_EA60' -and $_.Name -match '\((COM\d+)\)' } | Select-Object -First 1
  if ($device) { [regex]::Match($device.Name, '\((COM\d+)\)').Groups[1].Value }
}

# Oben rot, links gruen, unten blau, rechts gelb, erste LED jeder Seite weiss.
function Get-CornerPattern {
  $h = $Helligkeit
  $rgb = New-Object 'System.Collections.Generic.List[byte]'
  $seiten = @(
    @{ n = $Oben;   farbe = @($h, 0, 0) },
    @{ n = $Links;  farbe = @(0, $h, 0) },
    @{ n = $Unten;  farbe = @(0, 0, $h) },
    @{ n = $Rechts; farbe = @($h, $h, 0) })
  foreach ($seite in $seiten) {
    for ($i = 0; $i -lt $seite.n; $i++) {
      $farbe = if ($i -eq 0) { @($h, $h, $h) } else { $seite.farbe }
      foreach ($wert in $farbe) { $rgb.Add([byte]$wert) }
    }
  }
  , $rgb.ToArray()
}

$anzahl = $Oben + $Links + $Unten + $Rechts
$ende = (Get-Date).AddSeconds($Sekunden)

if ($Modus -eq 'Leitung') {
  $muster = Get-CornerPattern
  $link = $null
  try {
    while ((Get-Date) -lt $ende) {
      try {
        if (-not $link) {
          $name = if ($Port) { $Port } else { Find-Esp }
          if (-not $name) { throw 'nicht verbunden' }
          $link = New-Object AmbiLink $name
          Write-Host "$(Get-Date -Format HH:mm:ss)  Verbunden an $name"
          Start-Sleep -Milliseconds 500
        }
        $wert = $link.OneSecond($muster)
        $urteil, $farbe = if ($wert[1] -eq 0 -and $wert[0] -ge 110) { 'GUT', 'Green' }
                          elseif ($wert[0] -ge 60) { 'WACKELIG', 'Yellow' }
                          else { 'SCHLECHT', 'Red' }
        Write-Host ('{0}  {1,-9} {2,3} Bilder/s, {3} verloren, {4:F1} ms' -f (Get-Date -Format HH:mm:ss), $urteil, $wert[0], $wert[1], $wert[2]) -ForegroundColor $farbe
      } catch {
        if ($link) { try { $link.Dispose() } catch { } ; $link = $null }
        Write-Host "$(Get-Date -Format HH:mm:ss)  ESP32 nicht erreichbar, warte ..." -ForegroundColor DarkGray
        Start-Sleep -Seconds 1
      }
    }
  } finally {
    if ($link) { try { $link.Dispose() } catch { } }
  }
  return
}

if (-not $Port) { $Port = Find-Esp }
if (-not $Port) { throw 'Kein ESP32 gefunden. Steckt das USB-Kabel?' }

$link = New-Object AmbiLink $Port
try {
  Start-Sleep -Milliseconds 500
  $info = $link.Info()
  if (-not $info) { throw "Der ESP32 an $Port antwortet nicht." }
  "ESP32 an ${Port}: $info"

  if ($Modus -eq 'Verbindung') {
    $link.Measure($anzahl, $Sekunden)
  } else {
    $muster = Get-CornerPattern
    "Zeige $anzahl LEDs fuer $Sekunden Sekunden ..."
    $ohneAntwort = 0
    while ((Get-Date) -lt $ende) {
      if ($link.Send($muster) -lt 0) { $ohneAntwort++ }
      Start-Sleep -Milliseconds 200
    }
    [void]$link.Send((New-Object byte[] ($anzahl * 3)))
    "Fertig, ohne Antwort: $ohneAntwort"
  }
  $info = $link.Info()
  if ($info) { "Danach: $info" } else { 'Danach: keine Statuszeile (kann bei Firmware 1 vorkommen, ab Firmware 2 behoben)' }
} finally {
  $link.Dispose()
}
