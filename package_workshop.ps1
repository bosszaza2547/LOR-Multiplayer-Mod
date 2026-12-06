param(
    [string]$Configuration = "Release",
    [switch]$SkipBuild,
    [string]$OutputDir = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $PSScriptRoot "dist\Workshop"
}

if (-not $SkipBuild) {
    Write-Host "Building RuinaSimpleCoop ($Configuration)..." -ForegroundColor Cyan
    $prevAppData = $env:APPDATA
    try {
        $env:APPDATA = Join-Path $PSScriptRoot "obj\appdata"
        & dotnet build (Join-Path $PSScriptRoot "RuinaSimpleCoop.csproj") `
            -c $Configuration `
            -p:SkipModDeploy=true `
            -p:RestoreConfigFile=NuGet.Config `
            -p:RestorePackagesPath=obj/packages
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet build failed with exit code $LASTEXITCODE"
        }
    }
    finally {
        $env:APPDATA = $prevAppData
    }
}

$binDir = Join-Path $PSScriptRoot "bin\$Configuration"
$modDll = Join-Path $binDir "RuinaSimpleCoop.dll"
$harmonyDll = Join-Path $binDir "0Harmony.dll"

if (-not (Test-Path $modDll)) {
    throw "Missing built assembly: $modDll"
}

if (Test-Path $OutputDir) {
    Remove-Item -Recurse -Force $OutputDir
}

$asmDir = Join-Path $OutputDir "Assemblies"
New-Item -ItemType Directory -Force -Path $asmDir | Out-Null

Copy-Item -Force $modDll $asmDir
if (Test-Path $harmonyDll) {
    Copy-Item -Force $harmonyDll $asmDir
} else {
    Write-Warning "0Harmony.dll not found in $binDir. Users will need Harmony from another mod."
}

Copy-Item -Force (Join-Path $PSScriptRoot "StageModInfo.xml") $OutputDir

foreach ($folder in @("Data", "StaticInfo", "Resource")) {
    $srcFolder = Join-Path $PSScriptRoot $folder
    if (Test-Path $srcFolder) {
        $dstFolder = Join-Path $OutputDir $folder
        New-Item -ItemType Directory -Force -Path $dstFolder | Out-Null
        Copy-Item -Recurse -Force "$srcFolder\*" $dstFolder
    }
}

$previewSrc = Join-Path $PSScriptRoot "preview.png"
if (Test-Path $previewSrc) {
    Copy-Item -Force $previewSrc $OutputDir
} else {
    Write-Warning "preview.png not found in project root. Add a 512x512 (or 16:9) PNG image named 'preview.png' before uploading to Steam Workshop."
}

Write-Host ""
Write-Host "Workshop package ready at: $OutputDir" -ForegroundColor Green
Write-Host "Packaged files:" -ForegroundColor Cyan
Get-ChildItem -Recurse -File $OutputDir | ForEach-Object {
    $rel = $_.FullName.Substring($OutputDir.Length).TrimStart('\', '/')
    Write-Host "  - $rel"
}
Write-Host ""
Write-Host "Next step: Upload via SteamCMD using workshop_upload.vdf:" -ForegroundColor Yellow
Write-Host "  steamcmd +login <YOUR_STEAM_USERNAME> +workshop_build_item `"$PSScriptRoot\workshop_upload.vdf`" +quit"
