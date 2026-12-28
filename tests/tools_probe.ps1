param(
    [switch]$LiveShutdown,
    [string]$Exe = ''
)

$ErrorActionPreference = 'Stop'

if (-not $Exe) {
    $Exe = Get-ChildItem -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist') -Filter '*.exe' |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Exe -or -not (Test-Path -LiteralPath $Exe)) { throw 'Cannot find the built executable under dist.' }
$resolved = (Resolve-Path -LiteralPath $Exe).Path
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($resolved))
$serviceType = $assembly.GetType('SlimeChiChiChi.SystemToolsService', $true)
$flags = [Reflection.BindingFlags]'Static,Public,NonPublic'

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "FAIL: $Message" }
    Write-Output "OK $Message"
}

function Invoke-Static([string]$MethodName, [object[]]$Arguments) {
    $mi = $serviceType.GetMethod($MethodName, $flags)
    if ($null -eq $mi) { throw "Missing method $MethodName" }
    return $mi.Invoke($null, $Arguments)
}

try {
    # Driver links: only fixed, official vendor URLs can be returned.
    $nv = Invoke-Static 'GetDriverDownloadInfo' @('NVIDIA GeForce RTX 5060 Laptop GPU')
    Assert-True ($nv.IsSupported -and $nv.VendorKey -eq 'nvidia' -and $nv.Url -eq 'https://www.nvidia.cn/geforce/drivers/') 'NVIDIA official driver page'
    $amd = Invoke-Static 'GetDriverDownloadInfo' @('AMD Radeon(TM) Graphics')
    Assert-True ($amd.IsSupported -and $amd.VendorKey -eq 'amd' -and $amd.Url -eq 'https://www.amd.com/zh-cn/support/download/drivers.html') 'AMD official driver page'
    $intel = Invoke-Static 'GetDriverDownloadInfo' @('Intel(R) UHD Graphics')
    Assert-True ($intel.IsSupported -and $intel.VendorKey -eq 'intel' -and $intel.Url -eq 'https://www.intel.cn/content/www/cn/zh/download-center/home.html') 'Intel official driver page'
    $unknown = Invoke-Static 'GetDriverDownloadInfo' @('GameViewer Virtual Display Adapter')
    Assert-True (-not $unknown.IsSupported -and [string]::IsNullOrEmpty($unknown.Url)) 'unknown adapters do not get a guessed link'

    # Real Clevo/Insyde EC fan telemetry (read-only DCHU buffer id 12/13).
    $readerType = $assembly.GetType('SlimeChiChiChi.ClevoDchuFanReader', $true)
    $reader = [Activator]::CreateInstance($readerType, $true)
    try {
        $readArgs = @($null)
        $instanceFlags = [Reflection.BindingFlags]'Instance,Public,NonPublic'
        $fanOk = $readerType.GetMethod('TryRead', $instanceFlags).Invoke($reader, $readArgs)
        if ($fanOk -and $readArgs[0].Count -gt 0) {
            $fanSummary = @()
            foreach ($fan in $readArgs[0]) {
                Assert-True ([bool]$fan.HasRpm -and $fan.Source -eq 'Clevo DCHU' -and
                    $fan.SpeedRpm -ge 0 -and $fan.SpeedRpm -le 12000) ("Clevo DCHU fan {0}: {1:0} RPM" -f $fan.Name, $fan.SpeedRpm)
                $fanSummary += ("{0} {1:0} RPM, duty {2}%, {3} C" -f $fan.Name, $fan.SpeedRpm, $fan.DutyPercent, $fan.TemperatureC)
            }
            Write-Output ("OK fan telemetry summary: " + ($fanSummary -join ' | '))
        }
        else {
            Write-Output 'INFO Clevo DCHU fan telemetry unavailable on this host (not a Clevo/Insyde DCHU machine).'
        }
    }
    finally {
        $reader.Dispose()
    }

    # Shutdown validation and presentation helpers.
    Assert-True (-not (Invoke-Static 'IsValidShutdownMinutes' @(0))) '0 minutes rejected'
    Assert-True (Invoke-Static 'IsValidShutdownMinutes' @(1)) '1 minute accepted'
    Assert-True (Invoke-Static 'IsValidShutdownMinutes' @(1440)) '1440 minutes accepted'
    Assert-True (-not (Invoke-Static 'IsValidShutdownMinutes' @(1441))) '1441 minutes rejected'
    $countdown = Invoke-Static 'FormatCountdown' @([TimeSpan]::FromSeconds(904))
    Assert-True ($countdown -eq '00:15:04') 'countdown formatting'
    $badArgs = @(0, $null, $null)
    $badOk = Invoke-Static 'TryScheduleShutdown' $badArgs
    Assert-True (-not $badOk -and $badArgs[1] -eq [datetime]::MinValue -and $badArgs[2] -match '1–1440') 'invalid schedule is rejected before invoking Windows'
    if ($LiveShutdown) {
        $liveArgs = @(60, $null, $null)
        $scheduled = Invoke-Static 'TryScheduleShutdown' $liveArgs
        Assert-True ($scheduled -and $liveArgs[1] -gt [datetime]::UtcNow) 'live: Windows accepted a 60-minute schedule'
        Start-Sleep -Milliseconds 350
        $cancelArgs = @($null)
        $cancelled = Invoke-Static 'TryCancelShutdown' $cancelArgs
        Assert-True $cancelled 'live: Windows accepted cancellation'
        $cancelArgs2 = @($null)
        $cancelledAgain = Invoke-Static 'TryCancelShutdown' $cancelArgs2
        Assert-True $cancelledAgain 'live: cancellation is idempotent when nothing is pending'
    }

    # Auto-start uses only the current user's Run value. The test restores any
    # existing value, so it is safe to run on a real profile.
    $runPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $valueName = 'SlimeChiChiChi'
    $existingProps = Get-ItemProperty -Path $runPath -Name $valueName -ErrorAction SilentlyContinue
    $hadExisting = $null -ne $existingProps
    $existingValue = if ($hadExisting) { $existingProps.$valueName } else { $null }
    try {
        $setArgs = @($true, $null)
        Assert-True (Invoke-Static 'TrySetAutoStart' $setArgs) 'autostart enabled without elevation'
        $written = (Get-ItemProperty -Path $runPath -Name $valueName -ErrorAction Stop).$valueName
        $expected = Invoke-Static 'GetAutoStartCommand' @()
        Assert-True ($written -eq $expected -and $written.StartsWith('"')) 'autostart value is the quoted current executable'
        Assert-True (Invoke-Static 'IsAutoStartEnabled' @()) 'autostart state reads back as enabled'
        $clearArgs = @($false, $null)
        Assert-True (Invoke-Static 'TrySetAutoStart' $clearArgs) 'autostart disabled'
        Assert-True (-not (Invoke-Static 'IsAutoStartEnabled' @())) 'autostart state reads back as disabled'
    }
    finally {
        if ($hadExisting) {
            Set-ItemProperty -Path $runPath -Name $valueName -Value $existingValue -ErrorAction SilentlyContinue
        }
        else {
            Remove-ItemProperty -Path $runPath -Name $valueName -ErrorAction SilentlyContinue
        }
    }

    Write-Output 'TOOLS PROBE PASSED'
}
catch {
    Write-Output ("PROBE FAILED: " + $_.Exception.Message)
    Write-Output $_.InvocationInfo.PositionMessage
    Write-Output $_.ScriptStackTrace
    exit 1
}
