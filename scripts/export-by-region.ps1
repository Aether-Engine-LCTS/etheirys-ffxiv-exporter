# Export every atlas zone, one zip per region (region names with ??? grouped as misc).
# Run from the etheirys-ffxiv-exporter repo root on Windows PowerShell:
#   .\scripts\export-by-region.ps1
#   .\scripts\export-by-region.ps1 -Only la-noscea,thanalan
param(
  [string]$Sqpack = "C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack",
  [string]$OutRoot = ".\etheirys-v3-regions",
  [string[]]$Only = @()
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $OutRoot | Out-Null

$batches = [ordered]@{
  "misc" = "732,763,777,795,827,950,1055,1071,1140,1166,1168"  # ???: 11 zones
  "abalathia-s-spine" = "401,402,436,437,512,517,576,637,656,901"  # Abalathia's Spine: 10 zones
  "coerthas" = "155,294,366,377,397,418,419,429,559,886,968,979,1068"  # Coerthas: 13 zones
  "dravania" = "398,399,400,432,478"  # Dravania: 5 zones
  "gyr-abania" = "612,620,621,635,679,719,730,897"  # Gyr Abania: 8 zones
  "hingashi" = "628,629,641"  # Hingashi: 3 zones
  "ilsabard" = "509,957,958,963,1095"  # Ilsabard: 5 zones
  "la-noscea" = "128,129,134,135,136,137,138,139,177,180,281,293,389,536"  # La Noscea: 14 zones
  "mor-dhona" = "156"  # Mor Dhona: 1 zone
  "norvrandt" = "354,813,814,815,816,817,818,819,820,843,846,847,885,922"  # Norvrandt: 14 zones
  "othard" = "353,613,614,622,674,746,761,778,810,824"  # Othard: 10 zones
  "thanalan" = "130,131,140,141,144,145,146,147,178,292,341,348,390,535,796,934"  # Thanalan: 16 zones
  "the-black-shroud" = "132,133,148,152,153,154,179,340,364,374,391,534"  # The Black Shroud: 12 zones
  "the-northern-empty" = "956,962,990,995"  # The Northern Empty: 4 zones
  "the-sea-of-stars" = "959,960,997,1237,1291,1310,1319"  # The Sea of Stars: 7 zones
  "the-world-unsundered" = "961"  # The World Unsundered: 1 zone
  "unlost-world" = "1192,1295"  # Unlost World: 2 zones
  "xak-tural" = "1186,1190,1191,1200,1270,1300"  # Xak Tural: 6 zones
  "yok-tural" = "1185,1187,1188,1189,1195,1205"  # Yok Tural: 6 zones
}

foreach ($name in $batches.Keys) {
  if ($Only.Count -gt 0 -and ($Only -notcontains $name)) { continue }
  $dir = Join-Path $OutRoot $name
  dotnet run --project src/EtheirysExporter -c Release -- --sqpack $Sqpack --territories $batches[$name] --out $dir --skip-existing --verbose
  if ($LASTEXITCODE -ne 0) { Write-Warning "$name export exited with $LASTEXITCODE" }
  $zip = Join-Path $OutRoot "etheirys-v3-$name.zip"
  Compress-Archive -Path "$dir\*" -DestinationPath $zip -Force
  Get-ChildItem "$zip" | Select-Object Name, @{n="MB";e={[math]::Round($_.Length/1MB,1)}}
}
