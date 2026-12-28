param(
    [string]$Iscc = ''
)

# Builds the Windows installer for the app with Inno Setup (6.3+ / 7.x).
# Packages the current contents of dist\ (exe + WebView2 DLLs + web\).
# dist\data is user runtime data and is NEVER packaged.
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\build_installer.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\build_installer.ps1 -Iscc "C:\path\to\ISCC.exe"

$ErrorActionPreference = 'Stop'

$tools = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $tools
$dist = Join-Path $root 'dist'
$release = Join-Path $root 'release'
$iss = Join-Path $tools 'installer.iss'

function Find-Iscc {
    param([string]$Hint)
    if ($Hint) {
        if (-not (Test-Path -LiteralPath $Hint -PathType Leaf)) { throw "ISCC.exe not found: $Hint" }
        return (Resolve-Path -LiteralPath $Hint).Path
    }
    $candidates = New-Object System.Collections.Generic.List[string]
    if ($env:ISCC) { $candidates.Add($env:ISCC) }
    $pf = [Environment]::GetEnvironmentVariable('ProgramFiles')
    $pf86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    $local = [Environment]::GetFolderPath('LocalApplicationData')
    foreach ($base in @($pf, $pf86, (Join-Path $local 'Programs'))) {
        if (-not $base) { continue }
        foreach ($ver in @('Inno Setup 7', 'Inno Setup 6')) {
            $candidates.Add((Join-Path (Join-Path $base $ver) 'ISCC.exe'))
        }
    }
    $cmd = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($cmd) { $candidates.Add($cmd.Source) }
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c -PathType Leaf)) { return (Resolve-Path -LiteralPath $c).Path }
    }
    return $null
}

if (-not (Test-Path -LiteralPath $iss -PathType Leaf)) { throw "Missing installer script: $iss" }
if (-not (Test-Path -LiteralPath $dist -PathType Container)) { throw 'Missing dist folder. Run build.ps1 first.' }

$exes = @(Get-ChildItem -LiteralPath $dist -Filter '*.exe' -File)
if ($exes.Count -ne 1) { throw "Expected exactly one exe in dist, found $($exes.Count). Run build.ps1 first." }
$exe = $exes[0]

$required = @(
    (Join-Path $dist 'Microsoft.Web.WebView2.Core.dll'),
    (Join-Path $dist 'Microsoft.Web.WebView2.WinForms.dll'),
    (Join-Path $dist 'WebView2Loader.dll'),
    (Join-Path $dist 'web'),
    (Join-Path $dist 'web\index.html')
)
foreach ($item in $required) {
    if (-not (Test-Path -LiteralPath $item)) { throw "Missing file or folder in dist: $item. Run build.ps1 first." }
}

$isccPath = Find-Iscc -Hint $Iscc
if (-not $isccPath) {
    throw 'ISCC.exe not found. Install Inno Setup 7 (or 6.3+) and/or pass -Iscc <path to ISCC.exe>.'
}

if (-not (Test-Path -LiteralPath $release -PathType Container)) {
    New-Item -ItemType Directory -Path $release | Out-Null
}

$start = Get-Date
Write-Output ("Compiler : " + $isccPath)
Write-Output ("App exe  : " + $exe.Name + " (" + $exe.Length + " bytes, version " + $exe.VersionInfo.FileVersion + ")")
Write-Output ("App SHA  : " + (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash)
if (Test-Path -LiteralPath (Join-Path $dist 'data')) {
    Write-Output 'Note     : dist\data exists (user data). It is excluded from the installer.'
}

& $isccPath $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

$built = Get-ChildItem -LiteralPath $release -Filter '*.exe' -File | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $built) { throw 'ISCC finished but no setup exe was found in release.' }
if ($built.LastWriteTime -lt $start.AddSeconds(-2)) { throw "No fresh setup exe in release (newest: $($built.Name))." }

Write-Output ''
Write-Output ("Setup    : " + $built.FullName)
Write-Output ("Size     : " + $built.Length + " bytes")
Write-Output ("SHA-256  : " + (Get-FileHash -LiteralPath $built.FullName -Algorithm SHA256).Hash)
Write-Output ("Version  : " + $built.VersionInfo.FileVersion)
