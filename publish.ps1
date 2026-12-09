<#
.SYNOPSIS
  Builds the portable BasicMedia app folder and its release zip.

.DESCRIPTION
  Output (in -Out, default .\dist):
    BasicMedia-<version>-win-x64\          the app folder: run BasicMedia.exe; data goes into its Data\ subfolder
    BasicMedia-<version>-win-x64.zip       the release asset the in-app updater downloads
    BasicMedia-<version>-win-x64.zip.sha256
  The folder holds files.manifest (every file of the package) so an update can remove files a newer version no longer ships.
  Self-contained: no .NET install is needed on the PC that runs it. Microsoft Edge WebView2 Runtime (part of Windows 10/11) plays web links.

.EXAMPLE
  .\publish.ps1                    # version from Directory.Build.props
.EXAMPLE
  .\publish.ps1 -Version 0.2.0     # what the release workflow runs for the tag v0.2.0
#>
param(
    [string]$Version,
    [string]$Out = 'dist',
    [switch]$NoZip
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $Version) { $Version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version }
$Version = "$Version".Trim().TrimStart('v')
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "Version '$Version' is not like 1.2.3 or 1.2.3-beta.1" }

$outDir = if ([IO.Path]::IsPathRooted($Out)) { $Out } else { Join-Path $root $Out }
$name = "BasicMedia-$Version-win-x64"
$appDir = Join-Path $outDir $name
if (Test-Path $appDir) { Remove-Item $appDir -Recurse -Force }
New-Item -ItemType Directory -Force $outDir | Out-Null

Write-Host "Publishing $name ..."
dotnet publish (Join-Path $root 'src\BasicMedia.Desktop\BasicMedia.Desktop.csproj') -c Release -r win-x64 --self-contained true `
    "-p:Version=$Version" -p:DebugType=none -p:DebugSymbols=false -o $appDir -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# Every file of the package, relative to the app folder (the manifest lists itself too).
$utf8 = New-Object System.Text.UTF8Encoding($false)
$files = @(Get-ChildItem $appDir -Recurse -File | ForEach-Object { $_.FullName.Substring($appDir.Length + 1) }) + 'files.manifest'
[IO.File]::WriteAllLines((Join-Path $appDir 'files.manifest'), [string[]]($files | Sort-Object -Unique), $utf8)

if (-not $NoZip) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $outDir "$name.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    [IO.Compression.ZipFile]::CreateFromDirectory($appDir, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zip.sha256", "$hash  $name.zip`n", $utf8)
    $mb = [Math]::Round((Get-Item $zip).Length / 1MB, 1)
    Write-Host "Package: $zip ($mb MB)"
    Write-Host "SHA-256: $hash"
}
Write-Host "App folder: $appDir"
