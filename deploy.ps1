param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Library Of Ruina"
)

$ErrorActionPreference = "Stop"
$modDir = Join-Path $GameDir "LibraryOfRuina_Data\Mods\RuinaSimpleCoop"
$asmDir = Join-Path $modDir "Assemblies"

New-Item -ItemType Directory -Force -Path $asmDir | Out-Null
Copy-Item -Force "$PSScriptRoot\bin\Release\RuinaSimpleCoop.dll" $asmDir
Copy-Item -Force "$PSScriptRoot\bin\Release\0Harmony.dll" $asmDir
$localModInfo = (Get-Content -Raw "$PSScriptRoot\StageModInfo.xml") -replace '<Title>Ruina Simple Co-op</Title>', '<Title>Ruina Simple Co-op [LOCAL]</Title>'
Set-Content -Path (Join-Path $modDir "StageModInfo.xml") -Value $localModInfo -Encoding UTF8

foreach ($folder in @("Data", "StaticInfo", "Resource")) {
    $srcFolder = Join-Path $PSScriptRoot $folder
    if (Test-Path $srcFolder) {
        $dstFolder = Join-Path $modDir $folder
        New-Item -ItemType Directory -Force -Path $dstFolder | Out-Null
        Copy-Item -Recurse -Force "$srcFolder\*" $dstFolder
    }
}

Write-Host "Deployed RuinaSimpleCoop to: $modDir" -ForegroundColor Green
