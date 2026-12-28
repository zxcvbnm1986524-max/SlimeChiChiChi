param(
    [string]$Exe = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

if (-not $Exe) {
    $Exe = Get-ChildItem -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist') -Filter '*.exe' |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Exe -or -not (Test-Path -LiteralPath $Exe)) { throw 'Cannot find the built executable under dist.' }
$resolved = (Resolve-Path -LiteralPath $Exe).Path
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($resolved))
$type = $assembly.GetType('SlimeChiChiChi.DashboardView', $true)
$flags = [Reflection.BindingFlags]'Instance,Public,NonPublic'
$view = [Activator]::CreateInstance($type, $true)
$scale = 1.5
$graphics = $null
$bitmap = $null
$fonts = $null

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "FAIL: $Message" }
    Write-Output "OK $Message"
}

function Get-ViewField([string]$Name) {
    return $type.GetField($Name, $flags).GetValue($view)
}

function Invoke-ViewMouseDown([double]$LogicalX, [double]$LogicalY) {
    $x = [int][Math]::Round($LogicalX * $scale)
    $y = [int][Math]::Round($LogicalY * $scale)
    $mouseArgs = [Windows.Forms.MouseEventArgs]::new(
        [Windows.Forms.MouseButtons]::Left, 1, $x, $y, 0)
    $type.GetMethod('OnMouseDown', $flags).Invoke($view, @($mouseArgs)) | Out-Null
}

try {
    $type.GetMethod('SetScale', $flags).Invoke($view, @([single]$scale)) | Out-Null
    Assert-True ($type.GetField('_activePage', $flags).GetValue($view).ToString() -eq 'Memory') 'starts on memory page'

    # Shared sidebar navigation: logical (104,334) at 150% DPI.
    Invoke-ViewMouseDown 104 334
    Assert-True ($type.GetField('_activePage', $flags).GetValue($view).ToString() -eq 'Tools') 'sidebar click switches to system tools'

    # Draw the tools page once (offscreen) with a synthetic NVIDIA snapshot to build
    # its hit rectangles without depending on the host's GPU or battery hardware.
    $toolsPage = Get-ViewField '_toolsPage'
    $fontBookType = $assembly.GetType('SlimeChiChiChi.FontBook', $true)
    $fonts = [Activator]::CreateInstance($fontBookType, $true)
    $hwType = $assembly.GetType('SlimeChiChiChi.HardwareSnapshot', $true)
    $hw = [Activator]::CreateInstance($hwType, $true)
    $gpuType = $assembly.GetType('SlimeChiChiChi.GpuSnapshot', $true)
    $gpu = [Activator]::CreateInstance($gpuType, $true)
    $gpuType.GetField('Name').SetValue($gpu, 'NVIDIA GeForce RTX 5060 Laptop GPU')
    $gpuType.GetField('HasFanRpm').SetValue($gpu, $true)
    $gpuType.GetField('FanRpm').SetValue($gpu, [uint32]1850)
    $gpuType.GetField('HasFan').SetValue($gpu, $true)
    $gpuType.GetField('FanPercent').SetValue($gpu, 32.0)
    $gpus = $hwType.GetField('Gpus').GetValue($hw)
    $gpus.Add($gpu)
    $bitmap = New-Object Drawing.Bitmap 1800, 1170
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.ScaleTransform($scale, $scale)
    $drawArgs = @($graphics, $fonts, $hw, $false, $false, [DateTime]::UtcNow, 1.0, $false, $false)
    $toolsPage.GetType().GetMethod('Draw', $flags).Invoke($toolsPage, $drawArgs) | Out-Null
    Assert-True ($toolsPage.GetType().GetMethod('HitTest', $flags).Invoke($toolsPage, @([Drawing.PointF]::new(819, 480))).ToString() -eq 'driver') 'synthetic NVIDIA GPU exposes the driver button'

    # Preset "60 分" is the third button at logical (787,610); +5 is at (592,610).
    Invoke-ViewMouseDown 787 610
    $minutes = $toolsPage.GetType().GetProperty('ShutdownMinutes', $flags).GetValue($toolsPage, $null)
    Assert-True ([int]$minutes -eq 60) '60-minute preset updates the page state'
    $input = Get-ViewField '_shutdownInput'
    Assert-True ($input.Text -eq '60') 'preset syncs the editable minute field'

    Invoke-ViewMouseDown 592 610
    $minutes = $toolsPage.GetType().GetProperty('ShutdownMinutes', $flags).GetValue($toolsPage, $null)
    Assert-True ([int]$minutes -eq 65) '+5 minute button updates the duration'

    $input.Text = '1441'
    Assert-True (-not [bool](Get-ViewField '_shutdownInputValid')) '1441 is flagged as invalid input'
    Invoke-ViewMouseDown 959 661
    Assert-True (-not [bool](Get-ViewField '_shutdownScheduled')) 'invalid input cannot schedule shutdown'
    Assert-True (-not [bool](Get-ViewField '_shutdownInputValid')) 'invalid text stays flagged after Start click'
    Assert-True ([bool](Get-ViewField '_toastIsError')) 'invalid schedule shows an error toast'
    Assert-True ($input.Text -eq '1441') 'invalid text is not silently replaced'
    $input.Text = '1440'
    Assert-True ([bool](Get-ViewField '_shutdownInputValid')) '1440 is accepted as valid input'
    $minutes = $toolsPage.GetType().GetProperty('ShutdownMinutes', $flags).GetValue($toolsPage, $null)
    Assert-True ([int]$minutes -eq 1440) 'valid typed value updates the duration'

    Invoke-ViewMouseDown 104 136
    Assert-True ($type.GetField('_activePage', $flags).GetValue($view).ToString() -eq 'Memory') 'sidebar click returns to memory page'
    Write-Output 'UI V3 PROBE PASSED'
}
finally {
    if ($graphics) { $graphics.Dispose() }
    if ($bitmap) { $bitmap.Dispose() }
    if ($fonts) { $fonts.Dispose() }
    if ($view) { $view.Dispose() }
}
