param(
    [switch]$Clean,
    [switch]$SkipWeb
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'src'
$dist = Join-Path $root 'dist'
$assets = Join-Path $root 'assets'
$web = Join-Path $root 'web'
$webviewLib = Join-Path $root 'lib\webview2'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$py = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe'

if (-not (Test-Path -LiteralPath $csc)) {
    throw "Cannot find the .NET Framework 4.x compiler: $csc"
}
foreach ($name in @('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $webviewLib $name))) {
        throw "Missing WebView2 SDK file: $(Join-Path $webviewLib $name)"
    }
}
New-Item -ItemType Directory -Force -Path $dist | Out-Null
New-Item -ItemType Directory -Force -Path $assets | Out-Null

if ($Clean -or -not (Test-Path -LiteralPath (Join-Path $assets 'app.ico'))) {
    if (-not (Test-Path -LiteralPath $py)) {
        throw 'Cannot find the Python runtime used to generate the icon.'
    }
    & $py -X utf8 (Join-Path $root 'tools\make_icon.py')
    if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed.' }
}

# --- 1. Front-end (Vue 3 + @thegw/liquidglass-vue) ------------------------------
# Needs Node.js. SLIME_NODE_DIR may point at a portable Node folder; otherwise the
# portable copy under %TEMP%\opencode\buildtools is tried, then node on PATH.
if (-not $SkipWeb) {
    $nodeExe = $null
    $candidates = @()
    if ($env:SLIME_NODE_DIR) { $candidates += (Join-Path $env:SLIME_NODE_DIR 'node.exe') }
    $candidates += (Join-Path $env:TEMP 'opencode\buildtools\node\node-v22.24.0-win-x64\node.exe')
    $cmd = Get-Command node.exe -ErrorAction SilentlyContinue
    if ($cmd) { $candidates += $cmd.Source }
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) { $nodeExe = $c; break }
    }
    if (-not $nodeExe) {
        throw 'Cannot find Node.js to build web\. Set SLIME_NODE_DIR to a Node folder, put node on PATH, or pass -SkipWeb to reuse web\dist.'
    }
    $vite = Join-Path $web 'node_modules\vite\bin\vite.js'
    if (-not (Test-Path -LiteralPath $vite)) {
        throw "Front-end dependencies are missing: $vite. Run 'npm install' inside web\ first."
    }
    Push-Location $web
    try {
        & $nodeExe $vite build
        if ($LASTEXITCODE -ne 0) { throw "Front-end build failed (exit code $LASTEXITCODE)." }
    } finally {
        Pop-Location
    }
}

if (-not (Test-Path -LiteralPath (Join-Path $web 'dist\index.html'))) {
    throw 'Missing front-end output: web\dist\index.html'
}
if (Test-Path -LiteralPath (Join-Path $dist 'web')) {
    Remove-Item -LiteralPath (Join-Path $dist 'web') -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $web 'dist') -Destination (Join-Path $dist 'web') -Recurse -Force

# --- 2. C# host (C# 5 / .NET Framework 4.x csc.exe) ----------------------------
$sources = Get-ChildItem -LiteralPath $src -Filter '*.cs' | ForEach-Object { $_.FullName }
$asciiOut = Join-Path $dist 'SlimeChiChiChi.exe'
$brand = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('5Y+y6I6x5aeG5ZCD5ZCD5ZCD'))
$out = Join-Path $dist ($brand + '.exe')
$arguments = @(
    '/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001',
    ('/win32manifest:' + (Join-Path $src 'app.manifest')),
    ('/win32icon:' + (Join-Path $assets 'app.ico')),
    ('/resource:' + (Join-Path $assets 'slime-source.png') + ',SlimeChiChiChi.slime.png'),
    ('/out:' + $asciiOut),
    '/reference:System.dll', '/reference:System.Core.dll',
    '/reference:System.Management.dll',
    '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll',
    '/reference:System.Web.Extensions.dll',
    ('/reference:' + (Join-Path $webviewLib 'Microsoft.Web.WebView2.Core.dll')),
    ('/reference:' + (Join-Path $webviewLib 'Microsoft.Web.WebView2.WinForms.dll'))
) + $sources

& $csc @arguments
if ($LASTEXITCODE -ne 0) { throw "Compilation failed (exit code $LASTEXITCODE)." }

if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Force }
Move-Item -LiteralPath $asciiOut -Destination $out

# --- 3. Deploy WebView2 runtime files next to the exe ---------------------------
foreach ($name in @('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll')) {
    Copy-Item -LiteralPath (Join-Path $webviewLib $name) -Destination (Join-Path $dist $name) -Force
}

# Runtime data (settings.ini, history.tsv, shutdown.deadline) belongs to the machine that
# runs the app. Never ship developer settings such as "remember admin" pointing at a local
# path inside a zipped dist folder; the app recreates data\ on first use.
$dataDir = Join-Path $dist 'data'
if (Test-Path -LiteralPath $dataDir) {
    Remove-Item -LiteralPath $dataDir -Recurse -Force
}

# A low mandatory integrity label on the exe/folder makes Windows launch the app
# at Low Integrity (or show "Open File - Security Warning" every time). Keep the
# deploy folder and executable at Medium so normal double-click launches work.
$icacls = Join-Path $env:WINDIR 'System32\icacls.exe'
if (Test-Path -LiteralPath $icacls) {
    & $icacls $dist '/setintegritylevel' '(OI)(CI)Medium' | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Warning 'Could not set the dist folder integrity label to Medium.' }
    & $icacls $out '/setintegritylevel' 'Medium' | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Warning 'Could not set the executable integrity label to Medium.' }
}

$item = Get-Item -LiteralPath $out
Write-Output ("Build succeeded: {0} ({1:N0} bytes)" -f $item.FullName, $item.Length)
