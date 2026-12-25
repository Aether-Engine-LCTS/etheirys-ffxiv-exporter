# Export every atlas zone, one zip per expansion (~230-570 MB zipped each).
# Run from the etheirys-ffxiv-exporter repo root on Windows PowerShell:
#   .\scripts\export-by-expansion.ps1
#   .\scripts\export-by-expansion.ps1 -Only arr,heavensward
#   .\scripts\export-by-expansion.ps1 -Sqpack "D:\FFXIV\game\sqpack" -OutRoot ".\etheirys-v3"
# Requires 7-Zip (7z) only for splitting >1.9 GB archives; falls back to Compress-Archive.
param(
  [string]$Sqpack = "C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack",
  [string]$OutRoot = ".\etheirys-v3",
  [string[]]$Only = @()
)
$ErrorActionPreference = "Stop"
$sevenZip = (Get-Command 7z -ErrorAction SilentlyContinue).Source
New-Item -ItemType Directory -Force -Path $OutRoot | Out-Null

$batches = [ordered]@{
  "arr" = "128,129,130,131,132,133,134,135,136,137,138,139,140,141,144,145,146,147,148,152,153,154,155,156,177,178,179,180,281,292,293,294,340,341,348,364,366,374,377,389,390,391,534,535,536,641,796,979,1055,1068,1166"  # 51 zones
  "heavensward" = "397,398,399,400,401,402,418,419,429,432,436,437,478,512,517,559,576,637,656,886,901"  # 21 zones
  "stormblood" = "353,612,613,614,620,621,622,628,629,635,674,679,719,730,732,746,761,763,777,778,795,810,824,827"  # 24 zones
  "shadowbringers" = "354,813,814,815,816,817,818,819,820,843,846,847,885,897,922,934,950"  # 17 zones
  "endwalker" = "509,956,957,958,959,960,961,962,963,968,990,995,997,1071,1095,1140,1168,1237,1291,1310,1319"  # 21 zones
  "dawntrail" = "1185,1186,1187,1188,1189,1190,1191,1192,1195,1200,1205,1270,1295,1300"  # 14 zones
}

foreach ($name in $batches.Keys) {
  if ($Only.Count -gt 0 -and ($Only -notcontains $name)) { continue }
  $dir = Join-Path $OutRoot $name
  dotnet run --project src/EtheirysExporter -c Release -- --sqpack $Sqpack --territories $batches[$name] --out $dir --skip-existing --verbose
  if ($LASTEXITCODE -ne 0) { Write-Warning "$name export exited with $LASTEXITCODE" }
  $zip = Join-Path $OutRoot "etheirys-v3-$name.zip"
  if (Test-Path $zip) { Remove-Item $zip -Force }
  if ($sevenZip) { & $sevenZip a -tzip -mx=5 -v1900m $zip "$dir\*" | Out-Null }
  else { Compress-Archive -Path "$dir\*" -DestinationPath $zip -Force }
  Get-ChildItem "$zip*" | Select-Object Name, @{n="MB";e={[math]::Round($_.Length/1MB,1)}}
}
