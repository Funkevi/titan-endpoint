<#
.SYNOPSIS
    Assembles the unzip-and-run Windows package that is published on the Releases page.

.DESCRIPTION
    Takes the six native programs already built under out\build\release-manifest
    (see Build-ReleasePackage.ps1), publishes the dashboard with the .NET runtime inside,
    adds a private Python runtime for the rule engine, regenerates runtime-manifest.json
    for exactly these files, and zips the result with a SHA-256 checksum.

    The finished folder needs no .NET, Python or Visual C++ installation. Npcap is NOT
    included (its licence does not allow it); only the Network sensor needs it.

.PARAMETER OutputDirectory
    Where the package folder and zip are written.

.PARAMETER Version
    Used in the zip file name, for example 1.0.0.

.PARAMETER PythonHome
    A 64-bit CPython 3.12 or newer folder. Defaults to the one behind `python`.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$Version,
    [string]$PythonHome
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$package = Join-Path $OutputDirectory "TITAN-Endpoint"
if (Test-Path $package) { throw "$package already exists. Remove it or pick another folder." }
New-Item -ItemType Directory -Force $package | Out-Null

function Copy-Tree([string]$From, [string]$To, [string[]]$SkipDirectories = @(), [string[]]$SkipFiles = @()) {
    & robocopy.exe $From $To /E /NFL /NDL /NJH /NJS /NP /XD __pycache__ $SkipDirectories /XF *.pyc $SkipFiles | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copy failed: $From" }
}

# 1. Dashboard, with the .NET runtime inside the exe.
& dotnet publish (Join-Path $root "GUI\src\TitanEndpoint.App\TitanEndpoint.App.csproj") -c Release -r win-x64 `
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $package --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "Dashboard publish failed." }

# 2. Native programs, in the folders runtime-manifest.json expects, each with the Visual C++
#    runtime files beside it so nothing has to be installed.
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -property installationPath
$crt = Get-ChildItem "$vs\VC\Redist\MSVC\*\x64\Microsoft.VC*.CRT" -Directory | Sort-Object FullName | Select-Object -Last 1
if (-not $crt) { throw "The Visual C++ redistributable files were not found." }
$native = @(
    "PROCESS ENDPOINT\titan_fixed\out\build\release-manifest\bin\titan_process.exe",
    "NETOWRK ENDPOINT\out\build\release-manifest\titan.exe",
    "APP\out\build\release-manifest\bin\application_endpoint.exe",
    "FILEEE\out\build\release-manifest\bin\Release\file_test.exe",
    "PORT ENDPOINT\out\build\release-manifest\bin\usb_test.exe",
    "CORRELATOR\out\build\release-manifest\bin\correlator.exe"
)
foreach ($relative in $native) {
    $target = Join-Path $package (Split-Path $relative)
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item (Join-Path $root $relative) $target
    Copy-Item (Join-Path $crt.FullName "msvcp140.dll"), (Join-Path $crt.FullName "vcruntime140.dll"),
              (Join-Path $crt.FullName "vcruntime140_1.dll") $target
}

# 3. Rule engine: source, rule packs and a private Python runtime where the dashboard looks for it.
$engine = Join-Path $package "CUSTOM RULE"
foreach ($folder in "app", "intel", "knownrules", "public", "shared", "watcher") {
    Copy-Tree (Join-Path $root "CUSTOM RULE\$folder") (Join-Path $engine $folder)
}
foreach ($pack in "sigma", "titan", "wazuh") {
    Copy-Tree (Join-Path $root "CUSTOM RULE\data\rule_packs\$pack") (Join-Path $engine "data\rule_packs\$pack")
}
foreach ($file in "README.md", ".env.example", "watcher_capabilities.txt", "requirements-runtime.txt") {
    Copy-Item (Join-Path $root "CUSTOM RULE\$file") $engine
}
if (-not $PythonHome) { $PythonHome = & python -c "import sys; print(sys.base_prefix)" }
$python = Join-Path $engine ".venv\Scripts"
New-Item -ItemType Directory -Force $python | Out-Null
foreach ($file in "python.exe", "pythonw.exe", "python3.dll", "vcruntime140.dll", "vcruntime140_1.dll", "LICENSE.txt") {
    Copy-Item (Join-Path $PythonHome $file) $python
}
Copy-Item (Join-Path $PythonHome "python3??.dll") $python
Copy-Tree (Join-Path $PythonHome "DLLs") (Join-Path $python "DLLs") @() @("_tkinter.pyd", "tcl*.dll", "tk*.dll")
Copy-Tree (Join-Path $PythonHome "Lib") (Join-Path $python "Lib") @("test", "idlelib", "tkinter", "turtledemo", "site-packages", "ensurepip")
$site = Join-Path $python "Lib\site-packages"
& python -m pip install --disable-pip-version-check --no-user --only-binary ":all:" --quiet --target $site `
    -r (Join-Path $root "CUSTOM RULE\requirements-runtime.txt")
if ($LASTEXITCODE -ne 0) { throw "Installing the rule engine's packages failed." }
foreach ($extra in "bin", "pythonwin", "isapi", "adodbapi", "PyWin32.chm") {
    $path = Join-Path $site $extra
    if (Test-Path $path) { Remove-Item -Recurse -Force $path }
}

# 4. Documents, integrity manifest and checksums for exactly these files.
foreach ($file in "APPLICATION_WALKTHROUGH.md", "release\THIRD-PARTY-LICENSES.txt", "GUI\scripts\START-HERE.txt") {
    Copy-Item (Join-Path $root $file) $package
}
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "Generate-RuntimeManifest.ps1") -TitanRoot $package
if ($LASTEXITCODE -ne 0) { throw "The runtime manifest is incomplete." }

$zip = Join-Path $OutputDirectory "TITAN-Endpoint-$Version-windows-x64.zip"
& "$env:SystemRoot\System32\tar.exe" -a -c -f $zip -C $OutputDirectory "TITAN-Endpoint"
if ($LASTEXITCODE -ne 0) { throw "Creating the zip failed." }
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
"$hash  $(Split-Path $zip -Leaf)" | Out-File "$zip.sha256" -Encoding ascii
Write-Host "Wrote $zip"
Write-Host "SHA-256 $hash"
