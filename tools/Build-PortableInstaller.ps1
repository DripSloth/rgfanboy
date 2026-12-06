#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$MakeNsis,
    [switch]$NoRestore,
    [switch]$KeepStage
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$compiler = (Resolve-Path -LiteralPath $MakeNsis).Path
$dotnet = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $dotnet) {
    $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
}
$projectDirectory = Join-Path $repo 'src\RGfanboy.Desktop'
$project = Join-Path $projectDirectory 'RGfanboy.Desktop.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'The desktop project must declare a three-part release version.'
}
$workRoot = (New-Item -ItemType Directory -Force -Path (Join-Path $projectDirectory 'obj\portable-build')).FullName
$work = (New-Item -ItemType Directory -Path (Join-Path $workRoot ([guid]::NewGuid().ToString('N')))).FullName
$stage = Join-Path $work 'app'
$filename = "RGfanboy-$version-win-x64-Portable-Setup.exe"
$builtInstaller = Join-Path $work $filename
$previousTemp, $previousTmp = $env:TEMP, $env:TMP

try {
    $env:TEMP = $work
    $env:TMP = $work
    # The unpackaged WinUI build output contains the app's PRI and XBF resources.
    $arguments = @('build', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=false', '-p:DebugType=None', '-p:DebugSymbols=false', '-warnaserror', '-o', $stage)
    if ($NoRestore) { $arguments += '--no-restore' }
    & $dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet build exited with code $LASTEXITCODE." }

    foreach ($cliFile in @('RGfanboy.Discovery.exe', 'RGfanboy.Discovery.deps.json', 'RGfanboy.Discovery.runtimeconfig.json')) {
        $item = Join-Path $stage $cliFile
        if (Test-Path -LiteralPath $item) { Remove-Item -LiteralPath $item }
    }
    $requiredFiles = @('RGfanboy.exe', 'RGfanboy.dll', 'coreclr.dll', 'hostfxr.dll', 'Microsoft.UI.Xaml.dll',
        'RGfanboy.pri', 'App.xbf', 'MainWindow.xbf', 'MainPage.xbf', 'Assets\AppIcon.ico')
    foreach ($required in $requiredFiles) {
        if (!(Test-Path -LiteralPath (Join-Path $stage $required) -PathType Leaf)) {
            throw "Self-contained build is missing $required."
        }
    }

    $licenses = (New-Item -ItemType Directory -Path (Join-Path $stage 'Licences')).FullName
    Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $compiler) 'COPYING') -Destination (Join-Path $licenses 'NSIS-COPYING.txt')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'portable-installer\MPL-2.0.txt') -Destination $licenses
    $assets = Get-Content -LiteralPath (Join-Path $projectDirectory 'obj\project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
    $dependencies = Get-Content -LiteralPath (Join-Path $stage 'RGfanboy.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    $notices = [System.Collections.Generic.List[string]]::new()
    $notices.AddRange([string[]]@(
        'RGfanboy uses the following third-party components.',
        'PawnIO is installed separately. AMD telemetry uses the library already installed with the graphics driver.',
        'NSIS installer source: https://sourceforge.net/projects/nsis/files/NSIS%203/',
        ''
    ))

    foreach ($entry in $dependencies.libraries.GetEnumerator() | Where-Object { $_.Value.type -ne 'project' }) {
        $packageId, $packageVersion = ($entry.Key -replace '^runtimepack\.') -split '/'
        if ($packageId -eq 'Microsoft.Web.WebView2.Core.Projection') { continue } # Shipped in Microsoft.Web.WebView2.
        $locations = foreach ($root in $assets.packageFolders.Keys) {
            Join-Path $root "$($packageId.ToLowerInvariant())\$packageVersion"
        }
        $package = $locations | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (-not $package) { throw "Missing package metadata for $packageId $packageVersion." }
        $spec = Get-ChildItem -LiteralPath $package -Filter '*.nuspec' -File | Select-Object -First 1
        $metadata = ([xml](Get-Content -LiteralPath $spec.FullName -Raw)).package.metadata
        $notices.Add("$packageId $packageVersion")
        if ($metadata.copyright) { $notices.Add([string]$metadata.copyright) }
        if ($metadata.licenseUrl) { $notices.Add([string]$metadata.licenseUrl) }
        if ($metadata.repository.commit -and $metadata.repository.url) {
            $notices.Add("Source: $($metadata.repository.url.TrimEnd('/') -replace '\.git$')/tree/$($metadata.repository.commit)")
        }
        foreach ($notice in Get-ChildItem -LiteralPath $package -File | Where-Object Name -Match '^(licen[cs]e|copying|.*notice)') {
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenses "$packageId-$($notice.Name)")
        }
        $notices.Add('')
    }

    $notices | Set-Content -LiteralPath (Join-Path $licenses 'Third-party.txt') -Encoding utf8
    @"
RGfanboy $version for Windows 11 x64

Open RGfanboy.exe. Windows requests administrator access when launched
from a standard session. The .NET and WinUI runtimes are in this folder.

For fan control and direct CPU telemetry, install the official signed
PawnIO driver once from https://pawnio.eu/. GPU telemetry uses the
installed AMD graphics driver.

To restore hardware output before signing in, select Home, Startup
options, Windows service, then Install and start in the desktop app.

Move the whole folder to relocate the app. Close RGfanboy before
moving or removing the folder. Profiles and startup preferences are
stored under %LOCALAPPDATA%\RGfanboy.

Third-party notices are in the Licences folder.
"@ | Set-Content -LiteralPath (Join-Path $stage 'Read me.txt') -Encoding utf8

    & $compiler /V2 /WX "/DRELEASE_VERSION=$version" "/DINSTALLER_PATH=$builtInstaller" "/DPUBLISH_DIR=$stage" (Join-Path $PSScriptRoot 'portable-installer\RGfanboy.nsi')
    if ($LASTEXITCODE -ne 0) { throw "MakeNSIS exited with code $LASTEXITCODE." }

    $dist = (New-Item -ItemType Directory -Path (Join-Path $repo 'dist') -Force).FullName
    $installer = Join-Path $dist $filename
    Copy-Item -LiteralPath $builtInstaller -Destination $installer -Force
    $sha256 = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
    "$sha256  $filename" | Set-Content -LiteralPath "$installer.sha256" -Encoding ascii
    Write-Output $installer
    if ($KeepStage) { Write-Output "Stage retained at $stage" }
}
finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
    if (!$KeepStage -and (Test-Path -LiteralPath $work -PathType Container)) {
        $resolved = (Resolve-Path -LiteralPath $work).Path
        if ((Split-Path -Parent $resolved) -eq $workRoot -and (Split-Path -Leaf $resolved) -match '^[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
