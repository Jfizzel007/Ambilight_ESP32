<#
  Uebersetzt das ESP32-Programm und spielt es auf.
    powershell -ExecutionPolicy Bypass -File tools\flash.ps1

  Dieses Board wechselt nicht von allein in den Programmiermodus. Waehrend das Skript wartet:
  BOOT gedrueckt halten, kurz RST druecken, BOOT loslassen. Die Ambilight-App muss beendet sein.
#>
param(
  [string] $Port = '',
  [string] $BuildPath = (Join-Path $env:LOCALAPPDATA 'Ambilight\firmware-build'),
  [ValidateRange(0.1, 60)] [double] $Minuten = 5,
  [switch] $OhneUebersetzen
)
$ErrorActionPreference = 'Stop'

$cli = (Get-Command arduino-cli -ErrorAction SilentlyContinue).Source
if (-not $cli) { $cli = Join-Path $env:ProgramFiles 'Arduino CLI\arduino-cli.exe' }
if (-not (Test-Path $cli)) { throw 'arduino-cli fehlt. Installation: https://arduino.github.io/arduino-cli/' }
$sketch = Join-Path (Split-Path $PSScriptRoot -Parent) 'firmware\ambilight_esp32'
$esptool = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Arduino15\packages\esp32\tools\esptool_py') -Recurse -Filter esptool.exe |
  Select-Object -First 1 -ExpandProperty FullName
if (-not $esptool) { throw 'esptool.exe fehlt. Ist das ESP32-Paket installiert?' }

if (-not $Port) {
  $device = Get-CimInstance Win32_PnPEntity | Where-Object { $_.DeviceID -match 'VID_10C4&PID_EA60' -and $_.Name -match '\((COM\d+)\)' } | Select-Object -First 1
  if (-not $device) { throw 'Kein ESP32 gefunden. Steckt das USB-Kabel?' }
  $Port = [regex]::Match($device.Name, '\((COM\d+)\)').Groups[1].Value
}

if (-not $OhneUebersetzen) {
  & $cli compile --fqbn esp32:esp32:esp32 --warnings all --jobs 0 --build-path $BuildPath $sketch
  if ($LASTEXITCODE -ne 0) { throw 'Uebersetzen fehlgeschlagen.' }
}

Write-Host 'Warte auf den Programmiermodus: BOOT halten, RST kurz druecken, BOOT loslassen ...'
$app = Join-Path $BuildPath 'ambilight_esp32.ino'
$ende = (Get-Date).AddMinutes($Minuten)
while ($true) {
  # "no-reset": Das Skript startet den ESP32 vorher nie selbst neu, sonst waere der Modus wieder weg.
  $ausgabe = & $esptool --chip esp32 --port $Port --baud 921600 --before no-reset --after hard-reset --connect-attempts 4 `
    write-flash -z --flash-mode keep --flash-freq keep --flash-size keep `
    0x1000 "$app.bootloader.bin" 0x8000 "$app.partitions.bin" 0xe000 (Join-Path $BuildPath 'boot_app0.bin') 0x10000 "$app.bin"
  if ($LASTEXITCODE -eq 0) { break }
  if ((Get-Date) -gt $ende) {
    $ausgabe | Write-Host
    throw 'Aufspielen fehlgeschlagen.'
  }
  Start-Sleep -Seconds 2
}
$ausgabe | Where-Object { $_ -match '^(Chip type|Wrote|Hash)' } | Write-Host
Write-Host 'Fertig, der ESP32 startet neu.'
