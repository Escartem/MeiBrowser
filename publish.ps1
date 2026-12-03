<#
    Builds MeiBrowser for every platform as a single executable and zips each one into dist/:
        MeiBrowser-<version>-win-x64.zip, -win-arm64, -linux-x64, -linux-arm64, -macos-x64, -macos-arm64

    Usage:   pwsh ./publish.ps1                    framework dependent, needs the .NET 10 runtime installed
             pwsh ./publish.ps1 -SelfContained     bundles the runtime, bigger but runs anywhere
             pwsh ./publish.ps1 -Only win-x64,linux-x64
#>
param(
    [switch]$SelfContained,
    [string[]]$Only
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$root    = $PSScriptRoot
$project = Join-Path $root "GUI/GUI.csproj"
$dist    = Join-Path $root "dist"
$staging = Join-Path $root "GUI/obj/publish"

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in $project" }

# runtime identifier -> name used in the zip
$targets = [ordered]@{
    "win-x64"     = "win-x64"
    "win-arm64"   = "win-arm64"
    "linux-x64"   = "linux-x64"
    "linux-arm64" = "linux-arm64"
    "osx-x64"     = "macos-x64"
    "osx-arm64"   = "macos-arm64"
}
if ($Only) {
    # "pwsh -File" hands "a,b" over as one string, and accept the macos-* names too
    $Only = $Only -split "," | ForEach-Object { $_.Trim() -replace "^macos-", "osx-" } | Where-Object { $_ }
    $unknown = $Only | Where-Object { $_ -notin $targets.Keys }
    if ($unknown) { throw "Unknown target(s): $($unknown -join ', '). Pick from: $($targets.Keys -join ', ')" }
}

New-Item -ItemType Directory -Force $dist | Out-Null
$built = @()

foreach ($rid in $targets.Keys) {
    if ($Only -and $rid -notin $Only) { continue }

    $label = "MeiBrowser-$version-$($targets[$rid])"
    $out   = Join-Path $staging $rid
    Write-Host "`n==> $label" -ForegroundColor Cyan

    if (Test-Path $out) { Remove-Item -Recurse -Force $out }

    dotnet publish $project -c Release -r $rid -o $out `
        -p:PublishSingleFile=true `
        -p:SelfContained=$($SelfContained.IsPresent.ToString().ToLower()) `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:IncludeAllContentForSelfExtract=true `
        -p:DebugType=None -p:DebugSymbols=false `
        -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $rid" }

    # SkiaSharp ships debug symbols for its native libraries on Windows, nobody needs those
    $files = Get-ChildItem $out -File | Where-Object Extension -ne ".pdb"
    if ($files.Count -ne 1) { Write-Warning "$rid produced $($files.Count) files instead of one: $($files.Name -join ', ')" }

    # Zipped by hand so the Linux / macOS binary keeps its executable bit (rwxr-xr-x)
    $zip = Join-Path $dist "$label.zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    $archive = [System.IO.Compression.ZipFile]::Open($zip, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            $entry = [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive, $file.FullName, $file.Name, [System.IO.Compression.CompressionLevel]::Optimal)
            if (-not $rid.StartsWith("win")) {
                $mode = if ($file.Extension -eq "") { 0x81ED } else { 0x81A4 }   # 0755 for the binary, 0644 otherwise
                $entry.ExternalAttributes = $mode -shl 16
            }
        }
    }
    finally { $archive.Dispose() }

    $built += [pscustomobject]@{ Zip = "$label.zip"; SizeMB = [math]::Round((Get-Item $zip).Length / 1MB, 1) }
}

Remove-Item -Recurse -Force $staging -ErrorAction SilentlyContinue
Write-Host ""
$built | Format-Table -AutoSize
Write-Host "Done, zips are in $dist" -ForegroundColor Green
